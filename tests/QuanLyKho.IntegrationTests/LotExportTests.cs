using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class LotExportTests
{
    public static int Run()
    {
        int passed=0;
        var policy=new WarehouseLotPolicy(1,"SE Asia Standard Time",true,true,true,"SYNTHETIC UNIT FIXTURE; not PO approval");
        var now=new DateTimeOffset(2026,11,26,18,0,0,TimeSpan.Zero);
        var day=new DateOnly(2026,11,27);
        var arrived=new DateTimeOffset(2026,11,1,0,0,0,TimeSpan.Zero);
        LotExportCandidate Lot(int id,decimal q,int location=10,int days=1)=>new(new(id,1,location,5,q,day.AddDays(days),arrived),id.ToString("X16"));
        var a=Lot(1,10);var b=Lot(2,8,11,2);
        var source=new LotExportSource(100,1,10,5,12);
        LotExportPlan Plan(LotExportSource[] sources,LotExportCandidate[]? candidates=null,WarehouseLotPolicy? rule=null,
            Dictionary<int,decimal>? held=null,Dictionary<int,bool>? expiry=null)=>LotExportPlanner.Plan(rule??policy,now,sources,
                candidates??[a,b],expiry??new(){{5,true}},held??new(){{5,0}});
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-EXPORT-{++passed:D2} {name}");}
        void Assert(bool ok){if(!ok)throw new Exception("Lot export/clock assertion failed.");}
        void Reject<T>(Action action) where T:Exception {try{action();}catch(T){return;}throw new Exception($"Expected {typeof(T).Name}.");}
        Check("Warehouse-day-is-not-UTC-day",()=>Assert(WarehouseLotClock.LocalDate(now,policy)==day));
        Check("Local-midnight-boundary-is-exact",()=>
        {
            var midnight=new DateTimeOffset(2026,11,26,17,0,0,TimeSpan.Zero);
            Assert(WarehouseLotClock.LocalDate(midnight.AddTicks(-1),policy)==day.AddDays(-1));
            Assert(WarehouseLotClock.LocalDate(midnight,policy)==day);
        });
        Check("Same-instant-with-different-offset-has-same-warehouse-day",()=>
            Assert(WarehouseLotClock.LocalDate(now,policy)==WarehouseLotClock.LocalDate(now.ToOffset(TimeSpan.FromHours(-8)),policy)));
        Check("Western-warehouse-can-still-be-on-previous-day",()=>
            Assert(WarehouseLotClock.LocalDate(new(2026,11,27,2,0,0,TimeSpan.Zero),policy with{WindowsTimeZoneId="Pacific Standard Time"})==day.AddDays(-1)));
        Check("DST-spring-and-fall-instant-conversion-is-unambiguous",()=>
        {
            var east=policy with{WindowsTimeZoneId="Eastern Standard Time"};
            Assert(WarehouseLotClock.LocalDate(new(2026,3,8,6,59,59,TimeSpan.Zero),east)==new DateOnly(2026,3,8));
            Assert(WarehouseLotClock.LocalDate(new(2026,3,8,7,0,0,TimeSpan.Zero),east)==new DateOnly(2026,3,8));
            Assert(WarehouseLotClock.LocalDate(new(2026,11,1,5,30,0,TimeSpan.Zero),east)==WarehouseLotClock.LocalDate(new(2026,11,1,6,30,0,TimeSpan.Zero),east));
        });
        Check("Missing-policy-approval-evidence-or-zone-fails-closed",()=>
        {
            foreach(var rule in new[]{policy with{PolicyApproved=false},policy with{PolicyEvidence=" "},policy with{WarehouseId=0},policy with{WindowsTimeZoneId=""},
                policy with{PolicyEvidence=new string('x',501)},policy with{WindowsTimeZoneId=new string('x',129)},policy with{WindowsTimeZoneId=" UTC "}})
                Reject<ArgumentException>(()=>WarehouseLotClock.LocalDate(now,rule));
            Reject<TimeZoneNotFoundException>(()=>WarehouseLotClock.LocalDate(now,policy with{WindowsTimeZoneId="Invalid synthetic zone 999"}));
        });
        Check("Inclusive-and-exclusive-expiry-day-are-explicit",()=>
        {
            Assert(WarehouseLotClock.IsEligible(day,day,true,true));
            Assert(!WarehouseLotClock.IsEligible(day,day,true,false));
            Assert(!WarehouseLotClock.IsEligible(day.AddDays(-1),day,false,true));
            Assert(WarehouseLotClock.IsEligible(null,day,false,false)&&!WarehouseLotClock.IsEligible(null,day,true,true));
        });
        Check("Global-FEFO-signals-native-location-reallocation",()=>
        {
            var plan=Plan([source]);
            Assert(plan.RequiresSourceReallocation&&plan.Allocations.Count==0&&plan.SuggestedPicks.Count==2);
            Assert(plan.SuggestedPicks[0].LotId==1&&plan.SuggestedPicks[0].Quantity==10&&plan.SuggestedPicks[1].Quantity==2);
        });
        Check("Matching-source-distribution-maps-each-lot-and-rowversion",()=>
        {
            var plan=Plan([source with{BaseQuantity=10},source with{ExportDetailId=101,LocationId=11,BaseQuantity=2}]);
            Assert(!plan.RequiresSourceReallocation&&plan.Allocations.Count==2&&plan.WarehouseDate==day);
            Assert(plan.Allocations[0].BalanceVersion=="0000000000000001"&&plan.Allocations[1].ExportDetailId==101);
        });
        Check("One-source-line-can-use-multiple-lots",()=>
        {
            var plan=Plan([source],[a,b with{Lot=b.Lot with{LocationId=10}}]);
            Assert(plan.Allocations.Count==2&&plan.Allocations.All(row=>row.ExportDetailId==100)&&plan.Allocations.Sum(row=>row.BaseQuantity)==12);
        });
        Check("Two-source-lines-cannot-double-spend-one-lot",()=>
        {
            var plan=Plan([source with{BaseQuantity=6},source with{ExportDetailId=101,BaseQuantity=4}],[a]);
            Assert(plan.Allocations.Count==2&&plan.Allocations.Sum(row=>row.BaseQuantity)==10);
            Reject<InvalidOperationException>(()=>Plan([source with{BaseQuantity=6},source with{ExportDetailId=101,BaseQuantity=5}],[a]));
        });
        Check("Protected-reservations-include-unspent-own-order-commitments",()=>
        {
            Assert(!Plan([source with{BaseQuantity=3}],held:new(){{5,15}}).RequiresSourceReallocation);
            Reject<InvalidOperationException>(()=>Plan([source with{BaseQuantity=4}],held:new(){{5,15}}));
        });
        Check("Expired-quarantine-unverified-and-inactive-excluded",()=>
        {
            var rejected=new[]{a with{Lot=a.Lot with{ExpiryDate=day.AddDays(-1)}},a with{Lot=a.Lot with{IsQuarantine=true}},
                a with{Lot=a.Lot with{IsVerified=false}},a with{Lot=a.Lot with{IsActive=false}}};
            foreach(var candidate in rejected)Reject<InvalidOperationException>(()=>Plan([source with{BaseQuantity=1}],[candidate]));
        });
        Check("Opening-cohort-needs-explicit-approved-policy",()=>
        {
            var opening=a with{IsOpeningCohort=true};
            Reject<InvalidOperationException>(()=>Plan([source with{BaseQuantity=1}],[opening],policy with{OpeningCohortFifoAllowed=false}));
            Assert(Plan([source with{BaseQuantity=1}],[opening]).Allocations.Single().LotId==1);
        });
        Check("Exclusive-day-rule-also-applies-in-allocation",()=>
        {
            var lastDay=a with{Lot=a.Lot with{ExpiryDate=day}};
            Assert(Plan([source with{BaseQuantity=1}],[lastDay]).Allocations.Count==1);
            Reject<InvalidOperationException>(()=>Plan([source with{BaseQuantity=1}],[lastDay],policy with{ExpiryDayInclusive=false}));
        });
        Check("FIFO-for-optional-expiry-still-excludes-expired",()=>
        {
            var laterIdOlder=b with{Lot=b.Lot with{LocationId=10,ReceivedAt=arrived.AddDays(-1),ExpiryDate=null}};
            Assert(Plan([source with{BaseQuantity=1}],[a,laterIdOlder],expiry:new(){{5,false}}).SuggestedPicks.Single().LotId==2);
        });
        Check("Foreign-warehouse-or-SKU-cannot-cover-shortage",()=>
        {
            Reject<InvalidOperationException>(()=>Plan([source],[a,b with{Lot=b.Lot with{WarehouseId=2}}]));
            Reject<InvalidOperationException>(()=>Plan([source],[a,b with{Lot=b.Lot with{ProductId=6}}]));
        });
        Check("Invalid-source-or-duplicate-detail-rejected",()=>
        {
            foreach(var row in new[]{source with{WarehouseId=2},source with{BaseQuantity=.001m},source with{BaseQuantity=0},source with{LocationId=0}})
                Reject<ArgumentException>(()=>Plan([row]));
            Reject<ArgumentException>(()=>Plan([source,source]));
        });
        Check("Missing-policy-or-reservation-snapshot-rejected",()=>
        {
            Reject<ArgumentException>(()=>Plan([source],expiry:new()));
            Reject<ArgumentException>(()=>Plan([source],held:new()));
        });
        Check("Invalid-rowversion-and-duplicate-balance-rejected",()=>
        {
            Reject<ArgumentException>(()=>Plan([source],[a with{BalanceVersion="placeholder"}]));
            Reject<ArgumentException>(()=>Plan([source],[a,a]));
        });
        Check("Aggregate-quantity-and-holds-can-exceed-one-row-decimal18",()=>
        {
            const decimal max=9999999999999999.99m;
            var plan=Plan([source with{BaseQuantity=max},source with{ExportDetailId=101,LocationId=11,BaseQuantity=max}],
                [a with{Lot=a.Lot with{Available=max}},b with{Lot=b.Lot with{Available=max}}]);
            Assert(plan.Allocations.Sum(row=>row.BaseQuantity)==max*2&&!plan.RequiresSourceReallocation);
            Assert(LotAllocator.Plan([a.Lot with{Available=max},b.Lot with{Available=max}],1,5,1,day,true,max+1).Requested==1);
        });
        Check("Input-order-does-not-change-canonical-allocation",()=>
        {
            LotExportSource[] lines=[source with{BaseQuantity=10},source with{ExportDetailId=101,LocationId=11,BaseQuantity=2}];
            var forward=Plan(lines);var reverse=Plan(lines.Reverse().ToArray(),[b,a]);
            Assert(forward.SuggestedPicks.SequenceEqual(reverse.SuggestedPicks)&&forward.Allocations.SequenceEqual(reverse.Allocations));
        });
        Check("Proposal-does-not-mutate-source-and-is-read-only",()=>
        {
            var plan=Plan([source with{BaseQuantity=1}],[a]);
            Assert(a.Lot.Available==10&&((IList<LotExportAllocation>)plan.Allocations).IsReadOnly&&((IList<LotPick>)plan.SuggestedPicks).IsReadOnly);
        });
        Console.WriteLine($"Lot export/warehouse-clock tests: {passed}/{passed}. No SQL posting, policy approval, HTTP/UI or full T09 acceptance claims.");
        return 0;
    }
}
