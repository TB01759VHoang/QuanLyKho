using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class LotCountApprovalTests
{
    public static int Run()
    {
        int passed=0;var now=new DateTimeOffset(2026,11,29,1,0,0,TimeSpan.Zero);var stockAt=now.UtcDateTime.AddDays(-1);
        var policy=new WarehouseLotPolicy(20,"SE Asia Standard Time",true,true,true,"SYNTHETIC COUNT APPROVAL TEST ONLY");
        var cell=new LotCountCell(1,20,50,40,10,stockAt);
        var a=new LotCountBalance(1,60,20,50,40,6,"ABCDEF0000000001",true,false,false,true,new(2026,12,31),now.AddDays(-2));
        var b=a with{LotId=61,Quantity=4};var snapshot=LotCountPlanner.Capture(new(10,20,1,now.AddHours(-1),true),[cell],[a,b]);
        LotCountFirst[] first=[new(1,60,6,2,now.AddMinutes(-20)),new(1,61,4,2,now.AddMinutes(-20))];
        LotCountSecond[] second=first.Select(x=>new LotCountSecond(x.StockCheckDetailId,x.LotId,x.Quantity,3,now.AddMinutes(-10),x.Quantity,x.EmployeeId,x.RecordedAt)).ToArray();
        LotCountPlan Lots(LotCountSecond[]? two=null)=>LotCountPlanner.Review(snapshot,[cell],[a,b],first,two??second,4,policy,now,new Dictionary<int,bool>{{40,true}},new Dictionary<int,decimal>{{40,0}});
        var tracked=new LotCountNativeState(1,20,50,40,true,10,null,null,null,stockAt,10,stockAt);
        var ordinary=new LotCountNativeState(2,20,51,41,false,100,100,5,now.AddMinutes(-30).UtcDateTime,stockAt,100,stockAt);
        LotCountApprovalPlan Plan(LotCountNativeState[]? rows=null,LotCountNativeRecount[]? recounts=null,LotCountNativeGap[]? gaps=null,
            LotCountPlan? lots=null,LotCountFirst[]? one=null,LotCountSecond[]? two=null,int creator=1,int reviewer=4)=>
            LotCountApprovalPlanner.Plan(lots??Lots(),one??first,two??second,rows??[tracked,ordinary],recounts??[],gaps??[],creator,reviewer,now);
        void Assert(bool ok){if(!ok)throw new Exception("Count approval contract failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-COUNT-APPROVE-{++passed:D2} {name}");}
        void Reject(string code,Action action)
        {try{action();}catch(LotCountValidationException error)when(error.Code==code){return;}throw new Exception("Expected count approval rejection: "+code);}
        void RejectType<T>(Action action)where T:Exception{try{action();}catch(T){return;}throw new Exception($"Expected {typeof(T).Name}.");}
        Check("Unchanged-mixed-count-can-close-with-an-independent-approval",()=>
        {
            var p=Plan();Assert(!p.RequiresPosting&&p.NativeDeltaCount==0&&p.Cells.Count==2&&p.ReviewedByEmployeeId==4);
            var c=p.Cells.Single(x=>x.IsTracked);Assert(c.FirstEmployeeId==2&&c.SecondEmployeeId==3&&c.FirstQuantity==10&&c.SecondQuantity==10&&c.StockVersion==stockAt);
        });
        Check("Pure-lot-net-zero-variance-keeps-an-adjustment-header-required",()=>
        {
            var two=new[]{second[0] with{Quantity=5},second[1] with{Quantity=5}};var p=Plan(lots:Lots(two),two:two);
            Assert(p.RequiresPosting&&p.NativeDeltaCount==0&&p.Lots.Deltas.Count==2);
        });
        Check("Untracked-variance-alone-still-requires-native-adjustment",()=>
        {
            var p=Plan(rows:[tracked,ordinary with{ActualQuantity=99.5m}]);
            Assert(p.RequiresPosting&&!p.Lots.RequiresPosting&&p.NativeDeltaCount==1&&p.Cells.Single(x=>!x.IsTracked).QuantityChange==-.5m);
        });
        Check("Native-two-unit-threshold-is-preserved",()=>Reject("NATIVE_RECOUNT_REQUIRED",()=>Plan(rows:
            [tracked,ordinary with{SystemQuantity=1000,CurrentQuantity=1000,ActualQuantity=998}])));
        Check("Native-two-percent-threshold-is-preserved",()=>Reject("NATIVE_RECOUNT_REQUIRED",()=>Plan(rows:
            [tracked,ordinary with{SystemQuantity=10,CurrentQuantity=10,ActualQuantity=9.8m}])));
        Check("Native-required-recount-remains-authoritative-and-audited",()=>
        {
            var row=ordinary with{ActualQuantity=98};var r=new LotCountNativeRecount(2,98,99,6,now.AddMinutes(-5).UtcDateTime);
            var c=Plan(rows:[tracked,row],recounts:[r]).Cells.Single(x=>!x.IsTracked);
            Assert(c.FirstQuantity==98&&c.SecondQuantity==99&&c.FirstEmployeeId==5&&c.SecondEmployeeId==6&&c.QuantityChange==-1);
        });
        Check("Native-small-shortage-still-needs-recount-when-holds-are-endangered",()=>Reject("NATIVE_RECOUNT_REQUIRED",()=>Plan(rows:
            [tracked,ordinary with{SystemQuantity=1,CurrentQuantity=1,ActualQuantity=.99m}],gaps:[new(41,-.01m,0)])));
        Check("Native-final-held-shortage-is-not-subsidized-by-tracked-stock",()=>Reject("HELD_SHORTAGE",()=>Plan(gaps:[new(41,-1,-1)])));
        Check("Creator-or-any-lot-counter-cannot-approve",()=>
        {
            Reject("INDEPENDENT_REVIEW",()=>Plan(creator:4));
            Reject("INDEPENDENT_REVIEW",()=>Plan(reviewer:2,lots:Lots() with{ReviewedByEmployeeId=2}));
            Reject("INDEPENDENT_REVIEW",()=>Plan(reviewer:3,lots:Lots() with{ReviewedByEmployeeId=3}));
        });
        Check("Untracked-first-or-second-counter-cannot-approve",()=>
        {
            Reject("INDEPENDENT_REVIEW",()=>Plan(rows:[tracked,ordinary with{CountedByEmployeeId=4}]));
            Reject("INDEPENDENT_REVIEW",()=>Plan(recounts:[new(2,100,100,4,now.AddMinutes(-5).UtcDateTime)]));
        });
        Check("Old-native-quantity-without-counter-time-or-stock-version-is-blocked",()=>
        {
            Reject("NATIVE_FIRST",()=>Plan(rows:[tracked,ordinary with{CountedByEmployeeId=null}]));
            Reject("NATIVE_FIRST",()=>Plan(rows:[tracked,ordinary with{CountedAt=null}]));
            Reject("STALE_NATIVE",()=>Plan(rows:[tracked,ordinary with{SnapshotStockVersion=null}]));
        });
        Check("Native-current-quantity-version-or-missing-stock-blocks-approval",()=>
        {
            foreach(var row in new[]{ordinary with{CurrentQuantity=99},ordinary with{CurrentStockVersion=stockAt.AddTicks(1)},ordinary with{CurrentQuantity=null,CurrentStockVersion=null}})
                Reject("STALE_NATIVE",()=>Plan(rows:[tracked,row]));
        });
        Check("Tracked-native-first-count-is-never-overwritten-as-if-it-were-lot-audit",()=>Reject("LEGACY",()=>Plan(rows:
            [tracked with{ActualQuantity=10,CountedByEmployeeId=2,CountedAt=now.AddMinutes(-20).UtcDateTime},ordinary])));
        Check("Tracked-and-native-scope-must-match-exactly",()=>
        {
            Reject("NATIVE_SOURCE",()=>Plan(rows:[ordinary]));
            Reject("NATIVE_SOURCE",()=>Plan(rows:[tracked,ordinary with{WarehouseId=21}]));
            Reject("NATIVE_SOURCE",()=>Plan(rows:[tracked,tracked]));
            Reject("NATIVE_SOURCE",()=>Plan(rows:[tracked with{ProductId=42},ordinary]));
        });
        Check("Lot-cell-round-timestamps-and-totals-must-remain-consistent",()=>
        {
            Reject("AUDIT",()=>Plan(one:[first[0],first[1] with{RecordedAt=first[1].RecordedAt.AddTicks(1)}]));
            Reject("AUDIT",()=>Plan(lots:Lots() with{Cells=[Lots().Cells[0] with{SecondQuantity=9}]}));
            Reject("AUDIT",()=>Plan(one:[first[0],first[0]]));
        });
        Check("Malformed-or-out-of-scope-native-recounts-and-hold-gaps-are-rejected",()=>
        {
            Reject("NATIVE_RECOUNT",()=>Plan(recounts:[new(1,10,10,6,now.UtcDateTime)]));
            Reject("NATIVE_RECOUNT",()=>Plan(recounts:[new(2,100,100,6,now.AddSeconds(1).UtcDateTime)]));
            Reject("NATIVE_HOLD",()=>Plan(gaps:[new(40,-1,0)]));
            Reject("NATIVE_HOLD",()=>Plan(gaps:[new(41,.001m,0)]));
        });
        Check("Native-recount-binds-original-first-quantity-counter-and-time",()=>
        {
            foreach(var r in new[]{new LotCountNativeRecount(2,99,100,6,now.UtcDateTime),new(2,100,100,5,now.UtcDateTime),new(2,100,100,6,now.AddHours(-2).UtcDateTime)})
                Reject("NATIVE_RECOUNT",()=>Plan(recounts:[r]));
        });
        string source=new('A',64),review=new('C',64),policyVersion=new('B',16);var day=new DateOnly(2026,11,29);
        string Hash(int id=10,int revision=5,string? s=null,string? r=null,string? p=null,DateOnly? date=null,string reason="Kiểm kê")=>
            LotCountApprovalRequest.Hash(id,revision,s??source,r??review,p??policyVersion,date??day,reason);
        Check("Approval-request-binds-native-id-rounds-source-review-policy-date-and-reason",()=>
        {
            foreach(string changed in new[]{Hash(id:11),Hash(revision:6),Hash(s:new('D',64)),Hash(r:new('D',64)),Hash(p:new('D',16)),Hash(date:day.AddDays(1)),Hash(reason:"Lý do khác")})
                Assert(Hash()!=changed);
        });
        Check("Approval-request-normalizes-hex-and-outer-reason-whitespace-only",()=>
        {
            Assert(Hash()==Hash(s:source.ToLowerInvariant(),r:review.ToLowerInvariant(),p:policyVersion.ToLowerInvariant(),reason:"  Kiểm kê  "));
            var old=CultureInfo.CurrentCulture;try{string expected=Hash();CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("vi-VN");Assert(Hash()==expected);}finally{CultureInfo.CurrentCulture=old;}
        });
        Check("Malformed-approval-context-or-reason-is-rejected",()=>
        {
            foreach(var action in new Action[]{()=>Hash(id:0),()=>Hash(revision:1),()=>Hash(revision:int.MaxValue),()=>Hash(s:"bad"),()=>Hash(r:new('G',64)),
                ()=>Hash(date:DateOnly.MinValue),()=>Hash(reason:" "),()=>Hash(reason:new('A',251))})Reject("REQUEST",action);
        });
        using var db=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
            "Server=localhost;Database=QuanLyKho_Integration_Lots_ApprovalGuard;Integrated Security=True;Encrypt=False").Options);
        using var demo=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
            "Server=localhost;Database=QuanLyKho_Integration_Demo;Integrated Security=True;Encrypt=False").Options);
        var service=new LotCountDraftService(db);
        var admin=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,"4")],"unit"));
        void Approve(ClaimsPrincipal user,Guid? request=null,int id=10)=>service.ApproveAsync(user,request??Guid.NewGuid(),id,5,source,review,policyVersion,day,"Kiểm kê",default).GetAwaiter().GetResult();
        Check("Anonymous-and-one-permission-alone-cannot-preview-or-approve",()=>
        {
            foreach(var user in new[]{new ClaimsPrincipal(),new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,"4"),new(Access.PermissionClaim,Access.Count)],"unit")),
                new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,"4"),new(Access.PermissionClaim,Access.ApproveCount)],"unit"))})
            {
                RejectType<UnauthorizedAccessException>(()=>Approve(user));RejectType<UnauthorizedAccessException>(()=>service.PreviewApprovalAsync(user,10,default).GetAwaiter().GetResult());
            }
        });
        Check("Approver-without-count-permission-passes-only-the-auth-guard",()=>
        {
            var user=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,"4"),new(Access.PermissionClaim,Access.WarehouseRead),new(Access.PermissionClaim,Access.ApproveCount)],"unit"));
            Reject("REQUEST",()=>Approve(user,id:0));
        });
        Check("Invalid-request-employee-document-and-review-token-stop-before-SQL",()=>
        {
            Reject("REQUEST",()=>Approve(admin,Guid.Empty));Reject("REQUEST",()=>Approve(admin,id:0));
            Reject("REQUEST",()=>service.PreviewApprovalAsync(admin,0,default).GetAwaiter().GetResult());
            RejectType<UnauthorizedAccessException>(()=>Approve(new(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin)],"unit"))));
            Reject("REQUEST",()=>service.ApproveAsync(admin,Guid.NewGuid(),10,5,source,"bad",policyVersion,day,"Kiểm kê",default).GetAwaiter().GetResult());
        });
        Check("Demo-catalog-is-blocked-and-unit-guards-never-open-SQL",()=>
        {
            var forbidden=new LotCountDraftService(demo);
            RejectType<InvalidOperationException>(()=>forbidden.PreviewApprovalAsync(admin,10,default).GetAwaiter().GetResult());
            RejectType<InvalidOperationException>(()=>forbidden.ApproveAsync(admin,Guid.NewGuid(),10,5,source,review,policyVersion,day,"Kiểm kê",default).GetAwaiter().GetResult());
            Assert(db.Database.GetDbConnection().State==System.Data.ConnectionState.Closed&&demo.Database.GetDbConnection().State==System.Data.ConnectionState.Closed);
        });
        Console.WriteLine($"Count approval planner/request/guard tests: {passed}/{passed}. No SQL approval, native adjustment, rollback, posting or concurrency execution claim.");
        return 0;
    }
}
