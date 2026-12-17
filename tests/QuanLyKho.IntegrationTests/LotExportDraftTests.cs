using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;

namespace QuanLyKho.IntegrationTests;

internal static class LotExportDraftTests
{
    public static int Run()
    {
        int passed=0;
        string source=new('A',64),policy=new('B',16);
        string Hash(int id=10,int revision=0,string? s=null,string? p=null)=>LotExportDraftRequest.Hash(id,revision,s??source,p??policy);
        void Assert(bool ok){if(!ok)throw new Exception("Export draft contract failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-EXPORT-DRAFT-{++passed:D2} {name}");}
        void Reject<T>(Action action)where T:Exception{try{action();}catch(T){return;}throw new Exception($"Expected {typeof(T).Name}.");}
        Check("Request-identity-binds-receipt-revision-source-and-policy",()=>
        {
            Assert(Hash()!=Hash(id:11)&&Hash()!=Hash(revision:1)&&Hash()!=Hash(s:new('C',64))&&Hash()!=Hash(p:new('C',16)));
        });
        Check("Hex-case-normalized-with-stable-digest",()=>Assert(Hash()==Hash(s:source.ToLowerInvariant(),p:policy.ToLowerInvariant())&&Hash().Length==64));
        Check("Invalid-hash-length-characters-and-context-rejected",()=>
        {
            foreach(var text in new[]{"",new string('G',64),new string('A',63)," "+source})
                Reject<LotExportValidationException>(()=>LotExportDraftRequest.Hash(10,0,text,policy));
            Reject<LotExportValidationException>(()=>Hash(id:0));
            Reject<LotExportValidationException>(()=>Hash(revision:-1));
            Reject<LotExportValidationException>(()=>Hash(revision:int.MaxValue));
            Reject<LotExportValidationException>(()=>Hash(p:new('G',16)));
            Reject<LotExportValidationException>(()=>Hash(p:new('B',15)));
        });
        using var isolated=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
            "Server=localhost;Database=QuanLyKho_Integration_Lots_GuardOnly;Integrated Security=True;Encrypt=False").Options);
        using var demo=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
            "Server=localhost;Database=QuanLyKho_Integration_Demo;Integrated Security=True;Encrypt=False").Options);
        var service=new LotExportDraftService(isolated);
        var admin=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,"1")],"unit"));
        void Save(ClaimsPrincipal user,Guid? request=null,int id=10)=>service.SaveAsync(user,request??Guid.NewGuid(),id,0,source,policy,default).GetAwaiter().GetResult();
        Check("Anonymous-save-and-preview-rejected-before-SQL",()=>
        {
            Reject<UnauthorizedAccessException>(()=>Save(new()));
            Reject<UnauthorizedAccessException>(()=>service.PreviewAsync(new(),10,default).GetAwaiter().GetResult());
        });
        Check("Sales-read-alone-cannot-prepare-export-lots",()=>
        {
            var user=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,"1"),new(Access.PermissionClaim,Access.SalesRead)],"unit"));
            Reject<UnauthorizedAccessException>(()=>Save(user));
        });
        Check("Missing-inactive-shaped-or-malformed-employee-claim-rejected",()=>
        {
            foreach(string value in new[]{"","0","-1","bad"})
                Reject<UnauthorizedAccessException>(()=>Save(new(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,value)],"unit"))));
        });
        Check("Empty-request-and-invalid-receipt-rejected-before-SQL",()=>
        {
            Reject<LotExportValidationException>(()=>Save(admin,Guid.Empty));
            Reject<LotExportValidationException>(()=>Save(admin,id:0));
            Reject<LotExportValidationException>(()=>service.PreviewAsync(admin,0,default).GetAwaiter().GetResult());
        });
        Check("Demo-save-and-preview-never-open-connection",()=>
        {
            var forbidden=new LotExportDraftService(demo);
            Reject<InvalidOperationException>(()=>forbidden.SaveAsync(admin,Guid.NewGuid(),10,0,source,policy,default).GetAwaiter().GetResult());
            Reject<InvalidOperationException>(()=>forbidden.PreviewAsync(admin,10,default).GetAwaiter().GetResult());
            Assert(demo.Database.GetDbConnection().State==System.Data.ConnectionState.Closed);
        });
        Check("All-unit-guard-checks-leave-isolated-connection-closed",()=>Assert(isolated.Database.GetDbConnection().State==System.Data.ConnectionState.Closed));
        Console.WriteLine($"Export draft request/guard tests: {passed}/{passed}. No database persistence, warehouse authorization query or HTTP claims.");
        return 0;
    }
}
