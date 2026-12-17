using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class SupplierReturnLotDraftTests
{
    public static int Run()
    {
        int passed=0;string source=new('A',64),policy=new('B',16),version="ABCDEF0000000001";
        var day=new DateOnly(2026,11,29);
        SupplierReturnLotInput[] lines=[new(1,100,60,.01m,version),new(2,100,61,2,version)];
        string Hash(int id=10,int revision=0,string? s=null,string? p=null,DateOnly? date=null,SupplierReturnLotInput[]? rows=null)=>
            LotSupplierReturnDraftRequest.Hash(id,revision,s??source,p??policy,date??day,rows??lines);
        void Assert(bool ok){if(!ok)throw new Exception("Supplier return draft contract failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-SUPPLIER-DRAFT-{++passed:D2} {name}");}
        void Reject<T>(Action action)where T:Exception{try{action();}catch(T){return;}throw new Exception($"Expected {typeof(T).Name}.");}
        Check("Hash-binds-document-revision-source-policy-and-warehouse-date",()=>
        {
            Assert(Hash()!=Hash(id:11)&&Hash()!=Hash(revision:1)&&Hash()!=Hash(s:new('C',64))
                &&Hash()!=Hash(p:new('C',16))&&Hash()!=Hash(date:day.AddDays(1)));
        });
        Check("Hash-binds-every-selected-origin-quantity-and-balance-version",()=>
        {
            foreach(var row in new[]{lines[0] with{PurchaseReturnDetailId=3},lines[0] with{SourcePostingId=101},lines[0] with{LotId=62},
                lines[0] with{Quantity=.02m},lines[0] with{ExpectedBalanceVersion="ABCDEF0000000002"}})
                Assert(Hash()!=Hash(rows:[row,lines[1]]));
        });
        Check("Order-hex-case-and-decimal-scale-normalized-without-changing-inputs",()=>
        {
            var input=new[]{lines[1] with{Quantity=2.00m,ExpectedBalanceVersion=version.ToLowerInvariant()},lines[0]};
            Assert(Hash()==Hash(s:source.ToLowerInvariant(),p:policy.ToLowerInvariant(),rows:input));
            Assert(input[0].PurchaseReturnDetailId==2&&input[0].ExpectedBalanceVersion==version.ToLowerInvariant());
        });
        Check("Hash-is-stable-across-current-culture",()=>
        {
            var old=CultureInfo.CurrentCulture;
            try{string expected=Hash();CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("vi-VN");Assert(Hash()==expected);
                CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("en-US");Assert(Hash()==expected);}
            finally{CultureInfo.CurrentCulture=old;}
        });
        Check("Invalid-context-date-and-hex-snapshots-rejected",()=>
        {
            Reject<SupplierReturnLotValidationException>(()=>Hash(id:0));
            foreach(int revision in new[]{-1,int.MaxValue})Reject<SupplierReturnLotValidationException>(()=>Hash(revision:revision));
            Reject<SupplierReturnLotValidationException>(()=>Hash(date:DateOnly.MinValue));
            foreach(string text in new[]{"",new string('A',63),new string('G',64)," "+source})
                Reject<SupplierReturnLotValidationException>(()=>Hash(s:text));
            foreach(string text in new[]{"",new string('B',15),new string('G',16)," "+policy})
                Reject<SupplierReturnLotValidationException>(()=>Hash(p:text));
        });
        Check("Invalid-line-identity-precision-version-and-boundaries-rejected",()=>
        {
            foreach(var row in new[]{lines[0] with{PurchaseReturnDetailId=0},lines[0] with{SourcePostingId=0},lines[0] with{LotId=0},
                lines[0] with{Quantity=0},lines[0] with{Quantity=-1},lines[0] with{Quantity=.001m},lines[0] with{Quantity=10000000000000000m},
                lines[0] with{ExpectedBalanceVersion=""},lines[0] with{ExpectedBalanceVersion=new('G',16)}})
                Reject<SupplierReturnLotValidationException>(()=>Hash(rows:[row]));
            Reject<SupplierReturnLotValidationException>(()=>Hash(rows:[]));
            Reject<SupplierReturnLotValidationException>(()=>Hash(rows:Enumerable.Repeat(lines[0],501).ToArray()));
            Reject<SupplierReturnLotValidationException>(()=>Hash(rows:[null!]));
            Reject<ArgumentNullException>(()=>LotSupplierReturnDraftRequest.Hash(10,0,source,policy,day,null!));
        });
        Check("Missing-age-stays-null-instead-of-inventing-a-receipt-date",()=>
        {
            var physical=new SupplierReturnLotPhysical(60,10,50,40,5,new(2026,12,31));
            var missing=new SupplierReturnLotBalance(physical,version,null);
            Assert(!missing.HasKnownAge&&missing.ReceivedAt is null);
            var actual=missing with{ReceivedAt=new DateTimeOffset(2026,11,20,1,0,0,TimeSpan.Zero)};
            Assert(actual.HasKnownAge&&actual.ReceivedAt!.Value.Year==2026&&missing.ReceivedAt is null);
        });
        using var isolated=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
            "Server=localhost;Database=QuanLyKho_Integration_Lots_GuardOnly;Integrated Security=True;Encrypt=False").Options);
        using var demo=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
            "Server=localhost;Database=QuanLyKho_Integration_Demo;Integrated Security=True;Encrypt=False").Options);
        var service=new LotSupplierReturnDraftService(isolated);
        var admin=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,"1")],"unit"));
        void Save(ClaimsPrincipal user,Guid? request=null,int id=10)=>service.SaveAsync(user,request??Guid.NewGuid(),id,0,source,policy,day,lines,default).GetAwaiter().GetResult();
        Check("Anonymous-and-unauthenticated-claims-cannot-preview-or-save",()=>
        {
            Reject<UnauthorizedAccessException>(()=>Save(new()));
            Reject<UnauthorizedAccessException>(()=>service.PreviewAsync(new(),10,default).GetAwaiter().GetResult());
            Reject<UnauthorizedAccessException>(()=>Save(new(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,"1")]))));
        });
        Check("One-permission-alone-does-not-authorize-preparation",()=>
        {
            foreach(string permission in new[]{Access.WarehouseRead,Access.ReturnWrite,Access.PostReturn,Access.PurchaseRead})
            {
                var user=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,"1"),new(Access.PermissionClaim,permission)],"unit"));
                Reject<UnauthorizedAccessException>(()=>Save(user));
                Reject<UnauthorizedAccessException>(()=>service.PreviewAsync(user,10,default).GetAwaiter().GetResult());
            }
        });
        Check("Employee-identity-required-even-for-admin",()=>
        {
            Reject<UnauthorizedAccessException>(()=>Save(new(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin)],"unit"))));
            foreach(string text in new[]{"","0","-1","bad"})Reject<UnauthorizedAccessException>(()=>Save(new(new ClaimsIdentity(
                [new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,text)],"unit"))));
        });
        Check("Invalid-request-and-document-rejected-before-SQL",()=>
        {
            Reject<SupplierReturnLotValidationException>(()=>Save(admin,Guid.Empty));
            Reject<SupplierReturnLotValidationException>(()=>Save(admin,id:0));
            Reject<SupplierReturnLotValidationException>(()=>service.PreviewAsync(admin,0,default).GetAwaiter().GetResult());
        });
        Check("Malformed-save-snapshots-rejected-before-SQL",()=>
        {
            Reject<SupplierReturnLotValidationException>(()=>service.SaveAsync(admin,Guid.NewGuid(),10,0,"bad",policy,day,lines,default).GetAwaiter().GetResult());
            Reject<SupplierReturnLotValidationException>(()=>service.SaveAsync(admin,Guid.NewGuid(),10,0,source,policy,DateOnly.MinValue,lines,default).GetAwaiter().GetResult());
        });
        Check("Demo-database-preview-and-save-leave-connection-closed",()=>
        {
            var forbidden=new LotSupplierReturnDraftService(demo);
            Reject<InvalidOperationException>(()=>forbidden.PreviewAsync(admin,10,default).GetAwaiter().GetResult());
            Reject<InvalidOperationException>(()=>forbidden.SaveAsync(admin,Guid.NewGuid(),10,0,source,policy,day,lines,default).GetAwaiter().GetResult());
            Assert(demo.Database.GetDbConnection().State==System.Data.ConnectionState.Closed);
        });
        Check("No-unit-guard-path-opens-isolated-database",()=>Assert(isolated.Database.GetDbConnection().State==System.Data.ConnectionState.Closed));
        Console.WriteLine($"Supplier draft request/guard tests: {passed}/{passed}. No SQL persistence, warehouse authorization query, replay, transaction or concurrency execution claims.");
        return 0;
    }
}
