using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class TransferLotReceivePostingTests
{
    public static int Run()
    {
        int passed=0;var now=new DateTimeOffset(2026,11,29,18,0,0,TimeSpan.Zero);var lot=new LotReceiptIdentity(1,5,"A",null,new DateOnly(2026,12,1));
        TransferLotReceiveOriginSnapshot incoming=new(1000,100,5,1,10,0,0,1,0,null);
        TransferLotBalance balance=new(lot,2,20,1,"000000000000000A",now.AddDays(-2));
        void Assert(bool value){if(!value)throw new Exception("Receipt posting guard assertion failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-RECEIVE-POST-{++passed:D2} {name}");}
        void Reject(Action action,string code){try{action();}catch(TransferLotValidationException e)when(e.Code==code){return;}throw new Exception("Expected "+code);}
        void Age(TransferLotReceiveOriginSnapshot[] origins,TransferLotBalance[] balances)=>TransferLotReceivePostingRules.ValidateDestinationAge(2,now,origins,balances);
        Check("new-arrival-or-empty-destination-does-not-invent-an-age-for-old-positive-stock",()=>{
            Age([incoming],[]);Age([incoming],[balance with{Quantity=0,ReceivedAt=null}]);Assert(balance.ReceivedAt==now.AddDays(-2));
        });
        Check("positive-destination-lot-with-missing-arrival-must-be-reconciled",()=>Reject(()=>Age([incoming],[balance with{ReceivedAt=null}]),"LEGACY_AGE"));
        Check("future-destination-arrival-cannot-be-used-as-established-provenance",()=>Reject(()=>Age([incoming],[balance with{ReceivedAt=now.AddTicks(1)}]),"LEGACY_AGE"));
        Check("same-lot-positive-stock-at-another-cell-is-checked-but-another-warehouse-is-not",()=>{
            Reject(()=>Age([incoming],[balance with{LocationId=21,ReceivedAt=null}]),"LEGACY_AGE");Age([incoming],[balance with{WarehouseId=3,ReceivedAt=null}]);
        });
        Check("loss-only-and-unselected-lots-do-not-require-an-incoming-age",()=>{
            Age([incoming with{Quantity=0,LostQuantity=1}],[balance with{ReceivedAt=null}]);Age([],[balance with{ReceivedAt=null}]);
            Age([incoming],[balance with{Lot=lot with{LotId=2},ReceivedAt=null}]);
        });
        Check("known-old-age-and-opening-cohort-are-preserved-without-mutating-snapshots",()=>{
            var cohort=balance with{IsOpeningCohort=true};Age([incoming],[cohort]);Assert(cohort.ReceivedAt==balance.ReceivedAt&&cohort.IsOpeningCohort&&cohort.Quantity==1);
        });
        ClaimsPrincipal User(string? employee="8",string[]? permissions=null,bool authenticated=true,bool admin=false)
        {
            var claims=new List<Claim>{new(Access.WarehouseClaim,"2")};if(employee is not null)claims.Add(new(Access.EmployeeClaim,employee));
            claims.AddRange((permissions??[Access.WarehouseRead,Access.Receive]).Select(x=>new Claim(Access.PermissionClaim,x)));if(admin)claims.Add(new(ClaimTypes.Role,Access.Admin));
            return new(new ClaimsIdentity(claims,authenticated?"unit-test":null));
        }
        void Context(string catalog,Action<TransferLotReceiveDraftService> action)
        {
            using var db=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer("Server=invalid-receive-post-unit;Database="+catalog+";Integrated Security=True;TrustServerCertificate=True").Options);
            action(new(db));Assert(db.Database.GetDbConnection().State==ConnectionState.Closed);
        }
        void Deny<T>(Action action)where T:Exception{try{action();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name);}
        Check("post-needs-authentication-warehouse-read-and-native-receiving-permission-before-SQL",()=>{
            foreach(var user in new[]{User(authenticated:false),User(permissions:[]),User(permissions:[Access.Receive]),User(permissions:[Access.WarehouseRead,Access.Transfer]),User(permissions:[Access.WarehouseRead,Access.Export])})
                Context("QuanLyKho_Integration_Lots_ReceivePosting_Unit",s=>Deny<UnauthorizedAccessException>(()=>s.PostAsync(user,Guid.NewGuid(),7,default).GetAwaiter().GetResult()));
        });
        Check("post-rejects-missing-or-invalid-employee-even-for-admin-before-SQL",()=>{
            foreach(string? employee in new[]{null,"0","-1","8.0",""})foreach(bool admin in new[]{false,true})
                Context("QuanLyKho_Integration_Lots_ReceivePosting_Unit",s=>Deny<UnauthorizedAccessException>(()=>s.PostAsync(User(employee,admin:admin),Guid.NewGuid(),7,default).GetAwaiter().GetResult()));
        });
        Check("post-demo-main-and-near-prefix-catalogs-remain-blocked-including-admin",()=>{
            foreach(string catalog in new[]{"QuanLyKho_Integration_Demo","QuanLyKho","QuanLyKho_Integration_LotsX_Test"})foreach(bool admin in new[]{false,true})
                Context(catalog,s=>Deny<InvalidOperationException>(()=>s.PostAsync(User(admin:admin),Guid.NewGuid(),7,default).GetAwaiter().GetResult()));
        });
        Check("post-empty-guid-or-invalid-transfer-stops-before-opening-SQL",()=>{
            Context("QuanLyKho_Integration_Lots_ReceivePosting_Unit",s=>{
                Reject(()=>s.PostAsync(User(),Guid.Empty,7,default).GetAwaiter().GetResult(),"REQUEST");
                Reject(()=>s.PostAsync(User(),Guid.NewGuid(),0,default).GetAwaiter().GetResult(),"REQUEST");
                Reject(()=>s.PostAsync(User(),Guid.NewGuid(),-1,default).GetAwaiter().GetResult(),"REQUEST");
            });
        });
        Console.WriteLine($"Receipt posting age/access guards: {passed}/{passed}. No SQL posting/rollback/concurrency claims.");return passed;
    }
}
