using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class LotCountDraftTests
{
    public static int Run()
    {
        int passed=0;string source=new('A',64),policy=new('B',16);var day=new DateOnly(2026,11,29);
        LotCountQuantity[] inputs=[new(60,.01m),new(61,2)];
        string Hash(int id=10,int detail=20,LotCountRound round=LotCountRound.First,int rev=0,string? s=null,string? p=null,DateOnly? date=null,LotCountQuantity[]? rows=null)=>
            LotCountDraftRequest.RoundHash(id,detail,round,rev,s??source,p??policy,date??day,rows??inputs);
        void Assert(bool ok){if(!ok)throw new Exception("Count draft contract failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-COUNT-DRAFT-{++passed:D2} {name}");}
        void Reject<T>(Action action)where T:Exception{try{action();}catch(T){return;}throw new Exception($"Expected {typeof(T).Name}.");}
        Check("Request-binds-count-cell-round-revision-source-policy-and-local-date",()=>
        {
            foreach(string changed in new[]{Hash(id:11),Hash(detail:21),Hash(round:LotCountRound.Second),Hash(rev:1),Hash(s:new('C',64)),
                Hash(p:new('C',16)),Hash(date:day.AddDays(1))})Assert(Hash()!=changed);
        });
        Check("Request-binds-every-lot-and-quantity",()=>
        {
            Assert(Hash()!=Hash(rows:[new(62,.01m),inputs[1]]));Assert(Hash()!=Hash(rows:[new(60,.02m),inputs[1]]));
        });
        Check("Order-case-decimal-scale-and-culture-do-not-change-request-intent",()=>
        {
            var old=CultureInfo.CurrentCulture;
            try{string expected=Hash();CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("vi-VN");
                Assert(Hash(s:source.ToLowerInvariant(),p:policy.ToLowerInvariant(),rows:[new(61,2.00m),inputs[0]])==expected);}
            finally{CultureInfo.CurrentCulture=old;}
        });
        Check("Malformed-round-context-is-rejected",()=>
        {
            foreach(var action in new Action[]{()=>Hash(id:0),()=>Hash(detail:0),()=>Hash(round:(LotCountRound)3),()=>Hash(rev:-1),()=>Hash(rev:int.MaxValue),
                ()=>Hash(date:DateOnly.MinValue),()=>Hash(s:"bad"),()=>Hash(p:new('Z',16))})Reject<LotCountValidationException>(action);
        });
        Check("Malformed-lot-quantity-and-null-rows-are-rejected",()=>
        {
            foreach(var row in new LotCountQuantity[]{new(0,1),new(-1,1),new(60,-1),new(60,.001m),new(60,10000000000000000m),new(null,1),null!})
                Reject<LotCountValidationException>(()=>Hash(rows:[row]));
            Reject<LotCountValidationException>(()=>Hash(rows:[]));
            Reject<ArgumentNullException>(()=>LotCountDraftRequest.RoundHash(10,20,LotCountRound.First,0,source,policy,day,null!));
        });
        Check("Duplicate-lots-and-duplicate-empty-observations-are-rejected",()=>
        {
            Reject<LotCountValidationException>(()=>Hash(rows:[inputs[0],inputs[0]]));
            Reject<LotCountValidationException>(()=>Hash(rows:[new(null,0),new(null,0)]));
        });
        Check("Empty-observation-is-explicit-and-distinct-from-an-existing-zero-lot",()=>
            Assert(Hash(rows:[new(null,0)])!=Hash(rows:[new(60,0)])));
        Check("Capture-and-round-commands-cannot-share-the-same-intent-hash",()=>
        {
            string capture=LotCountDraftRequest.CaptureHash(10,source,policy,day);
            Assert(capture!=Hash()&&capture!=LotCountDraftRequest.CaptureHash(11,source,policy,day));
            Reject<LotCountValidationException>(()=>LotCountDraftRequest.CaptureHash(0,source,policy,day));
        });
        var at=new DateTimeOffset(2026,11,29,0,0,0,TimeSpan.Zero);var stamp=at.UtcDateTime;
        var session=new LotCountSession(10,30,1,at,true);var cell=new LotCountCell(20,30,50,40,3,stamp.AddDays(-1));
        var a=new LotCountBalance(20,60,30,50,40,1,"ABCDEF0000000001",true,false,false,true,new(2026,12,31),at.AddDays(-3));
        var b=a with{LotId=61,Quantity=2,BalanceVersion="ABCDEF0000000002"};
        string Version(LotCountSession? context=null,LotCountCell[]? cells=null,LotCountBalance[]? rows=null,DateOnly? date=null,DateTime? updated=null,Dictionary<int,bool>? required=null)=>
            LotCountDraftRequest.SourceVersion(LotCountPlanner.Capture(context??session,cells??[cell],rows??[a,b]),date??day,updated??stamp,required??new(){{40,true}});
        Check("Source-version-excludes-proposed-capture-instant-and-normalizes-real-instant",()=>
            Assert(Version()==Version(context:session with{CapturedAt=at.AddHours(1)},rows:[b with{Quantity=2.00m,BalanceVersion=b.BalanceVersion.ToLowerInvariant()},
                a with{ReceivedAt=a.ReceivedAt!.Value.ToOffset(TimeSpan.FromHours(7))}])));
        Check("Source-version-binds-native-cell-quantity-version-and-full-set",()=>
        {
            Assert(Version()!=Version(cells:[cell with{StockVersion=cell.StockVersion.AddTicks(1)}]));
            Assert(Version()!=Version(cells:[cell with{SystemQuantity=4}],rows:[a with{Quantity=2},b]));
            Assert(Version()!=Version(cells:[cell,cell with{StockCheckDetailId=21,LocationId=51,SystemQuantity=0}]));
        });
        Check("Source-version-binds-lot-metadata-version-and-zero-rows",()=>
        {
            foreach(var row in new[]{a with{BalanceVersion="ABCDEF0000000003"},a with{IsVerified=false},a with{IsQuarantine=true},
                a with{IsActive=false},a with{ExpiryDate=day},a with{ReceivedAt=null},a with{IsOpeningCohort=true}})
                Assert(Version()!=Version(rows:[row,b]));
            Assert(Version()!=Version(rows:[a,b,b with{LotId=62,Quantity=0}]));
        });
        Check("Source-version-binds-creator-count-warehouse-and-native-check-date",()=>
        {
            Assert(Version()!=Version(context:session with{CreatedByEmployeeId=2}));
            Assert(Version()!=Version(context:session with{StockCheckId=11}));
            Assert(Version()!=Version(context:session with{WarehouseId=31},cells:[cell with{WarehouseId=31}],rows:[a with{WarehouseId=31},b with{WarehouseId=31}]));
            Assert(Version()!=Version(date:day.AddDays(1)));
        });
        Check("Source-version-binds-recount-policy-stamp-and-SKU-expiry-policy",()=>
        {
            Assert(Version()!=Version(updated:stamp.AddTicks(1)));Assert(Version()!=Version(required:new(){{40,false}}));
            Reject<LotCountValidationException>(()=>Version(required:[]));
            Reject<LotCountValidationException>(()=>Version(updated:default(DateTime)));
        });
        using var isolated=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
            "Server=localhost;Database=QuanLyKho_Integration_Lots_CountGuardOnly;Integrated Security=True;Encrypt=False").Options);
        using var demo=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
            "Server=localhost;Database=QuanLyKho_Integration_Demo;Integrated Security=True;Encrypt=False").Options);
        var service=new LotCountDraftService(isolated);
        var admin=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,"1")],"unit"));
        void Capture(ClaimsPrincipal user,Guid? request=null,int id=10)=>service.CaptureAsync(user,request??Guid.NewGuid(),id,source,policy,day,default).GetAwaiter().GetResult();
        void Save(ClaimsPrincipal user)=>service.SaveRoundAsync(user,Guid.NewGuid(),10,20,LotCountRound.First,0,source,policy,day,inputs,default).GetAwaiter().GetResult();
        Check("Anonymous-or-unauthenticated-claims-do-not-authorize-any-stage",()=>
        {
            foreach(var user in new[]{new ClaimsPrincipal(),new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,"1")]))})
            {
                Reject<UnauthorizedAccessException>(()=>service.PreviewAsync(user,10,default).GetAwaiter().GetResult());
                Reject<UnauthorizedAccessException>(()=>Capture(user));Reject<UnauthorizedAccessException>(()=>Save(user));
            }
        });
        Check("One-permission-alone-does-not-authorize-snapshot-or-count",()=>
        {
            foreach(string permission in new[]{Access.WarehouseRead,Access.Count,Access.ApproveCount,Access.PostCount})
            {
                var user=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,"1"),new(Access.PermissionClaim,permission)],"unit"));
                Reject<UnauthorizedAccessException>(()=>Capture(user));Reject<UnauthorizedAccessException>(()=>Save(user));
            }
        });
        Check("Employee-identity-is-required-even-for-an-admin",()=>
        {
            foreach(string text in new[]{"","0","-1","bad"})
            {
                var user=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,text)],"unit"));
                Reject<UnauthorizedAccessException>(()=>Capture(user));Reject<UnauthorizedAccessException>(()=>Save(user));
            }
        });
        Check("Invalid-document-request-and-round-are-rejected-before-SQL",()=>
        {
            Reject<LotCountValidationException>(()=>service.PreviewAsync(admin,0,default).GetAwaiter().GetResult());
            Reject<LotCountValidationException>(()=>Capture(admin,Guid.Empty));Reject<LotCountValidationException>(()=>Capture(admin,id:0));
            Reject<LotCountValidationException>(()=>service.SaveRoundAsync(admin,Guid.Empty,10,20,LotCountRound.First,0,source,policy,day,inputs,default).GetAwaiter().GetResult());
            Reject<LotCountValidationException>(()=>service.SaveRoundAsync(admin,Guid.NewGuid(),10,20,(LotCountRound)4,0,source,policy,day,inputs,default).GetAwaiter().GetResult());
        });
        Check("Malformed-snapshots-and-null-inputs-are-rejected-before-SQL",()=>
        {
            Reject<LotCountValidationException>(()=>service.CaptureAsync(admin,Guid.NewGuid(),10,"bad",policy,day,default).GetAwaiter().GetResult());
            Reject<LotCountValidationException>(()=>service.SaveRoundAsync(admin,Guid.NewGuid(),10,20,LotCountRound.First,0,source,policy,DateOnly.MinValue,inputs,default).GetAwaiter().GetResult());
            Reject<ArgumentNullException>(()=>service.SaveRoundAsync(admin,Guid.NewGuid(),10,20,LotCountRound.First,0,source,policy,day,null!,default).GetAwaiter().GetResult());
        });
        Check("Demo-database-is-rejected-without-opening-a-connection",()=>
        {
            var forbidden=new LotCountDraftService(demo);
            Reject<InvalidOperationException>(()=>forbidden.PreviewAsync(admin,10,default).GetAwaiter().GetResult());
            Reject<InvalidOperationException>(()=>forbidden.CaptureAsync(admin,Guid.NewGuid(),10,source,policy,day,default).GetAwaiter().GetResult());
            Reject<InvalidOperationException>(()=>forbidden.SaveRoundAsync(admin,Guid.NewGuid(),10,20,LotCountRound.First,0,source,policy,day,inputs,default).GetAwaiter().GetResult());
            Assert(demo.Database.GetDbConnection().State==System.Data.ConnectionState.Closed);
        });
        Check("Source-version-binds-lot-code-and-manufacture-date",()=>
        {
            Assert(Version()!=Version(rows:[a with{LotCode="A"},b]));
            Assert(Version()!=Version(rows:[a with{ManufactureDate=new(2026,1,1)},b]));
        });
        Check("All-unit-guard-paths-leave-isolated-connection-closed",()=>Assert(isolated.Database.GetDbConnection().State==System.Data.ConnectionState.Closed));
        Console.WriteLine($"Count draft request/guard tests: {passed}/{passed}. No SQL persistence, actor/warehouse query, replay, transaction or concurrency execution claims.");
        return 0;
    }
}
