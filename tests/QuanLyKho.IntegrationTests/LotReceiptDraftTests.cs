using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class LotReceiptDraftTests
{
    public static int Run()
    {
        int passed=0;
        var a=new LotReceiptInput(1,"A",new(2026,1,1),new(2027,1,1),6,0);
        var b=a with {LotCode="B",GoodQuantity=4};
        string Hash(params LotReceiptInput[] rows)=>LotReceiptDraftRequest.Hash(10,0,99,rows);
        void Assert(bool ok) {if(!ok) throw new Exception("Draft request assertion failed.");}
        void Check(string name,Action test) {test();Console.WriteLine($"PASS LOT-DRAFT-{++passed:D2} {name}");}
        void Reject<T>(Action action) where T:Exception {try{action();}catch(T){return;}throw new Exception($"Expected {typeof(T).Name}.");}
        Check("Reordered-input-has-identical-request-hash",()=>Assert(Hash(a,b)==Hash(b,a)));
        Check("Trimmed-code-and-decimal-scale-are-equivalent",()=>Assert(Hash(a)==Hash(a with {LotCode=" A ",GoodQuantity=6.00m})));
        Check("Culture-does-not-change-request-identity",()=>
        {
            var old=CultureInfo.CurrentCulture;
            try {CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("vi-VN");string vi=Hash(a);
                CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("en-US");Assert(Hash(a)==vi);}
            finally{CultureInfo.CurrentCulture=old;}
        });
        Check("Every-client-lot-field-affects-hash",()=>
        {
            foreach(var row in new[]{a with{ImportDetailId=2},a with{LotCode="a"},a with{ManufactureDate=null},
                a with{ExpiryDate=null},a with{GoodQuantity=5},a with{BadQuantity=1},a with{QuantityBasis=LotReceiptQuantityBasis.ReceivingUnit}})
                Assert(Hash(a)!=Hash(row));
        });
        Check("Receipt-revision-and-inspection-are-bound",()=>
        {
            Assert(Hash(a)!=LotReceiptDraftRequest.Hash(11,0,99,[a]));
            Assert(Hash(a)!=LotReceiptDraftRequest.Hash(10,1,99,[a]));
            Assert(Hash(a)!=LotReceiptDraftRequest.Hash(10,0,100,[a]));
        });
        Check("Invalid-request-bounds-rejected",()=>
        {
            Reject<LotReceiptValidationException>(()=>LotReceiptDraftRequest.Hash(0,0,99,[a]));
            Reject<LotReceiptValidationException>(()=>LotReceiptDraftRequest.Hash(10,-1,99,[a]));
            Reject<LotReceiptValidationException>(()=>LotReceiptDraftRequest.Hash(10,int.MaxValue,99,[a]));
            Reject<LotReceiptValidationException>(()=>LotReceiptDraftRequest.Hash(10,0,0,[a]));
            Reject<LotReceiptValidationException>(()=>Hash([]));
            Reject<LotReceiptValidationException>(()=>Hash(Enumerable.Repeat(a,501).ToArray()));
        });
        using var db=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
            "Server=localhost;Database=QuanLyKho_Integration_Demo;Integrated Security=True;Encrypt=False").Options);
        var service=new LotReceiptDraftService(db);
        var admin=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,"1")],"unit"));
        void Save(ClaimsPrincipal user,Guid request)=>service.SaveAsync(user,request,10,0,99,[a],default).GetAwaiter().GetResult();
        Check("Anonymous-rejected-before-SQL",()=>Reject<UnauthorizedAccessException>(()=>Save(new(),Guid.NewGuid())));
        Check("Missing-inspection-permission-rejected-before-SQL",()=>
        {
            var user=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,"1"),new(Access.PermissionClaim,Access.PurchaseRead)],"unit"));
            Reject<UnauthorizedAccessException>(()=>Save(user,Guid.NewGuid()));
        });
        Check("Missing-or-invalid-employee-rejected-before-SQL",()=>
        {
            foreach(string id in new[]{"","0","-1","bad"})
                Reject<UnauthorizedAccessException>(()=>Save(new(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,id)],"unit")),Guid.NewGuid()));
        });
        Check("Empty-request-id-rejected-before-SQL",()=>Reject<LotReceiptValidationException>(()=>Save(admin,Guid.Empty)));
        Check("Demo-database-rejected-before-connection-open",()=>
        {
            Reject<InvalidOperationException>(()=>Save(admin,Guid.NewGuid()));
            Assert(db.Database.GetDbConnection().State==System.Data.ConnectionState.Closed);
        });
        Console.WriteLine($"Lot draft request/guard tests: {passed}/{passed}. No SQL persistence claims.");
        return 0;
    }
}
