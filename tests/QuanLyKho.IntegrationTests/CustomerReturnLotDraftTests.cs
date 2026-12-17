using System.Globalization;
using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class CustomerReturnLotDraftTests
{
    public static int Run()
    {
        int passed=0;string source=new('A',64);
        CustomerReturnLotInput[] lines=[new(1,100,60,.01m),new(2,100,61,2)];
        string Hash(int id=10,int revision=0,string? version=null,CustomerReturnLotInput[]? rows=null)=>
            LotCustomerReturnDraftRequest.Hash(id,revision,version??source,rows??lines);
        void Assert(bool ok){if(!ok)throw new Exception("Customer return draft contract failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-CUSTOMER-DRAFT-{++passed:D2} {name}");}
        void Reject<T>(Action action)where T:Exception{try{action();}catch(T){return;}throw new Exception($"Expected {typeof(T).Name}.");}
        Check("Request-hash-binds-document-revision-source-and-every-line-field",()=>
        {
            Assert(Hash()!=Hash(id:11)&&Hash()!=Hash(revision:1)&&Hash()!=Hash(version:new('B',64)));
            foreach(var changed in new[]{lines[0] with{ReturnDetailId=3},lines[0] with{SourcePostingId=101},
                lines[0] with{LotId=62},lines[0] with{Quantity=.02m}})
                Assert(Hash()!=Hash(rows:[changed,lines[1]]));
        });
        Check("Input-order-hex-case-and-decimal-scale-have-stable-hash",()=>
            Assert(Hash()==Hash(version:source.ToLowerInvariant(),rows:[lines[1] with{Quantity=2.00m},lines[0]])&&Hash().Length==64));
        Check("Hash-does-not-depend-on-machine-culture",()=>
        {
            var old=CultureInfo.CurrentCulture;
            try{string expected=Hash();CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("vi-VN");Assert(Hash()==expected);
                CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("en-US");Assert(Hash()==expected);}
            finally{CultureInfo.CurrentCulture=old;}
        });
        Check("Invalid-request-revision-source-and-line-shape-rejected",()=>
        {
            foreach(int id in new[]{0,-1})Reject<CustomerReturnLotValidationException>(()=>Hash(id:id));
            foreach(int revision in new[]{-1,int.MaxValue})Reject<CustomerReturnLotValidationException>(()=>Hash(revision:revision));
            foreach(string version in new[]{"",new string('G',64),new string('A',63)," "+source})
                Reject<CustomerReturnLotValidationException>(()=>Hash(version:version));
            foreach(var row in new[]{lines[0] with{ReturnDetailId=0},lines[0] with{SourcePostingId=0},lines[0] with{LotId=0},
                lines[0] with{Quantity=0},lines[0] with{Quantity=-1},lines[0] with{Quantity=.001m},lines[0] with{Quantity=10000000000000000m}})
                Reject<CustomerReturnLotValidationException>(()=>Hash(rows:[row]));
            Reject<CustomerReturnLotValidationException>(()=>Hash(rows:[]));
            Reject<CustomerReturnLotValidationException>(()=>Hash(rows:Enumerable.Repeat(lines[0],501).ToArray()));
            Reject<CustomerReturnLotValidationException>(()=>Hash(rows:[null!]));
            Reject<ArgumentNullException>(()=>LotCustomerReturnDraftRequest.Hash(10,0,source,null!));
        });
        using var isolated=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
            "Server=localhost;Database=QuanLyKho_Integration_Lots_GuardOnly;Integrated Security=True;Encrypt=False").Options);
        using var demo=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
            "Server=localhost;Database=QuanLyKho_Integration_Demo;Integrated Security=True;Encrypt=False").Options);
        var requestWriter=new ClaimsPrincipal(new ClaimsIdentity([
            new(Access.EmployeeClaim,"1"),new(Access.PermissionClaim,Access.WarehouseRead),new(Access.PermissionClaim,Access.ReturnWrite)],"unit"));
        Check("Http-feature-gate-is-off-by-default-and-requires-return-claims-and-an-isolated-catalog",()=>
        {
            var disabled=new ReturnLotHttpGate(isolated,new ConfigurationBuilder().Build());
            Assert(!disabled.IsEnabled&&!disabled.AllowsDraft(requestWriter));
            var enabledConfiguration=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
                {[ReturnLotHttpGate.ConfigurationKey]="true"}).Build();
            var enabled=new ReturnLotHttpGate(isolated,enabledConfiguration);
            Assert(enabled.IsEnabled&&enabled.AllowsDraft(requestWriter));
            var reader=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,"1"),new(Access.PermissionClaim,Access.WarehouseRead)],"unit"));
            var noEmployee=new ClaimsPrincipal(new ClaimsIdentity([new(Access.PermissionClaim,Access.WarehouseRead),new(Access.PermissionClaim,Access.ReturnWrite)],"unit"));
            Assert(!enabled.AllowsDraft(reader)&&!enabled.AllowsDraft(noEmployee));
            Assert(!new ReturnLotHttpGate(demo,enabledConfiguration).IsEnabled);
            Assert(isolated.Database.GetDbConnection().State==System.Data.ConnectionState.Closed&&demo.Database.GetDbConnection().State==System.Data.ConnectionState.Closed);
        });
        var service=new LotCustomerReturnDraftService(isolated);
        var admin=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,"1")],"unit"));
        void Save(ClaimsPrincipal user,Guid? request=null,int id=10)=>service.SaveAsync(user,request??Guid.NewGuid(),id,0,source,lines,default).GetAwaiter().GetResult();
        Check("Anonymous-and-unauthenticated-claims-rejected-before-connection",()=>
        {
            Reject<UnauthorizedAccessException>(()=>Save(new()));
            Reject<UnauthorizedAccessException>(()=>service.PreviewAsync(new(),10,default).GetAwaiter().GetResult());
            Reject<UnauthorizedAccessException>(()=>Save(new(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,"1")]))));
        });
        Check("Read-only-or-write-only-permission-cannot-prepare-returns",()=>
        {
            foreach(string permission in new[]{Access.WarehouseRead,Access.ReturnWrite,Access.SalesRead,Access.PostReturn})
            {
                var user=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,"1"),new(Access.PermissionClaim,permission)],"unit"));
                Reject<UnauthorizedAccessException>(()=>Save(user));
                Reject<UnauthorizedAccessException>(()=>service.PreviewAsync(user,10,default).GetAwaiter().GetResult());
            }
        });
        Check("Missing-or-invalid-employee-identity-rejected",()=>
        {
            foreach(string value in new[]{"","0","-1","bad"})
                Reject<UnauthorizedAccessException>(()=>Save(new(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,value)],"unit"))));
        });
        Check("Missing-request-and-invalid-document-rejected-before-SQL",()=>
        {
            Reject<CustomerReturnLotValidationException>(()=>Save(admin,Guid.Empty));
            Reject<CustomerReturnLotValidationException>(()=>Save(admin,id:0));
            Reject<CustomerReturnLotValidationException>(()=>service.PreviewAsync(admin,0,default).GetAwaiter().GetResult());
        });
        Check("Demo-database-preview-and-save-fail-before-opening",()=>
        {
            var forbidden=new LotCustomerReturnDraftService(demo);
            Reject<InvalidOperationException>(()=>forbidden.PreviewAsync(admin,10,default).GetAwaiter().GetResult());
            Reject<InvalidOperationException>(()=>forbidden.SaveAsync(admin,Guid.NewGuid(),10,0,source,lines,default).GetAwaiter().GetResult());
            Assert(demo.Database.GetDbConnection().State==System.Data.ConnectionState.Closed);
        });
        Check("All-unit-guard-paths-leave-isolated-connection-closed",()=>
            Assert(isolated.Database.GetDbConnection().State==System.Data.ConnectionState.Closed));
        Console.WriteLine($"Customer return draft request/guard tests: {passed}/{passed}. No SQL persistence, scoped authorization query, replay or concurrency execution claims.");
        return 0;
    }
}
