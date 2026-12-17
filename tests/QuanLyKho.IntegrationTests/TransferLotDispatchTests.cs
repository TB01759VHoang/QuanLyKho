using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class TransferLotDispatchTests
{
    public static int Run()
    {
        int passed=0;const decimal max=9999999999999999.99m;
        var now=new DateTimeOffset(2026,11,29,18,0,0,TimeSpan.Zero);var day=new DateOnly(2026,11,30);var arrived=now.AddDays(-20);
        var document=new TransferLotDocument(7,1,2,"APPROVED");
        var policy=new WarehouseLotPolicy(1,"SE Asia Standard Time",true,true,true,"SYNTHETIC transfer test; not PO approval");
        var line=new TransferLotLine(100,7,5,1,10,2,20,10);
        TransferLotLocation[] locations=[new(10,1,false),new(11,1,false),new(20,2,false),new(21,2,false)];
        var lotA=new LotReceiptIdentity(1,5,"A",day.AddDays(-60),day.AddDays(1));var lotB=new LotReceiptIdentity(2,5,"B",day.AddDays(-60),day.AddDays(2));
        var a=new TransferLotBalance(lotA,1,10,10,"000000000000000a",arrived);var b=new TransferLotBalance(lotB,1,10,8,"000000000000000b",arrived.AddDays(1));
        TransferLotDispatchPlan Plan(TransferLotLine[]? rows=null,TransferLotBalance[]? balances=null,TransferLotLocation[]? places=null,
            TransferLotDocument? doc=null,WarehouseLotPolicy? rule=null,Dictionary<int,bool>? expiry=null,Dictionary<int,decimal>? held=null)
            =>TransferLotPlanner.PlanDispatch(doc??document,rule??policy,now,rows??[line],places??locations,balances??[a,b],expiry??new(){{5,true}},held??new(){{5,0}});
        void Assert(bool ok){if(!ok)throw new Exception("Transfer dispatch assertion failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-TRANSFER-DISPATCH-{++passed:D2} {name}");}
        void Reject(string code,Action action){try{action();}catch(TransferLotValidationException e)when(e.Code==code){return;}throw new Exception("Expected transfer dispatch rejection "+code);}
        Check("global-FEFO-preserves-native-line-and-frozen-identity",()=>{
            var p=Plan();var pick=p.Allocations.Single();Assert(!p.RequiresSourceReallocation&&p.WarehouseDate==day&&pick.TransferDetailId==100
                &&pick.TransferId==7&&pick.FromWarehouseId==1&&pick.ToWarehouseId==2&&pick.FromLocationId==10&&pick.ToLocationId==20&&pick.Lot==lotA&&pick.Quantity==10);
        });
        Check("one-native-line-can-dispatch-multiple-lots",()=>{
            var p=Plan([line with{Quantity=12}]);Assert(p.Allocations.Count==2&&p.Allocations[0].Quantity==10&&p.Allocations[1].Quantity==2);
        });
        Check("multiple-lines-cannot-spend-a-source-lot-twice",()=>{
            var p=Plan([line with{Quantity=6},line with{TransferDetailId=101,ToLocationId=21,Quantity=4}],[a]);
            Assert(p.Allocations.Count==2&&p.Allocations.Sum(x=>x.Quantity)==10);
            Reject("INSUFFICIENT_ELIGIBLE",()=>Plan([line with{Quantity=6},line with{TransferDetailId=101,Quantity=5}],[a]));
        });
        Check("wrong-native-source-location-requests-explicit-reallocation",()=>{
            var p=Plan([line with{Quantity=5}],[a with{LocationId=11},b]);
            Assert(p.RequiresSourceReallocation&&p.Allocations.Count==0&&p.SuggestedPicks.Single().LocationId==11&&line.FromLocationId==10);
        });
        Check("dispatch-protects-all-sales-holds-without-own-order-deduction",()=>{
            Assert(Plan([line with{Quantity=9}],held:new(){{5,9}}).Allocations.Sum(x=>x.Quantity)==9);
            Reject("INSUFFICIENT_ELIGIBLE",()=>Plan(held:new(){{5,9}}));
        });
        Check("hold-and-SKU-policy-snapshots-are-mandatory",()=>{
            Reject("POLICY",()=>Plan(held:new()));Reject("POLICY",()=>Plan(expiry:new()));
            foreach(decimal held in new[]{-1m,.001m,100000000000000000000000000m})Reject("POLICY",()=>Plan(held:new(){{5,held}}));
        });
        Check("unknown-or-future-warehouse-age-never-gets-a-fabricated-FIFO-date",()=>{
            foreach(var balance in new[]{a with{ReceivedAt=null},a with{ReceivedAt=now.AddTicks(1)}})
                Reject("INSUFFICIENT_ELIGIBLE",()=>Plan([line with{Quantity=1}],[balance]));
        });
        Check("expired-unverified-and-inactive-physical-stock-is-not-shippable",()=>{
            foreach(var balance in new[]{a with{Lot=lotA with{ExpiryDate=day.AddDays(-1)}},a with{IsActive=false},
                a with{Lot=new(1,5,"__UNVERIFIED__",null,null,false)},a with{Lot=lotA with{ManufactureDate=day.AddDays(1)}}})
                Reject("INSUFFICIENT_ELIGIBLE",()=>Plan([line with{Quantity=1}],[balance]));
        });
        Check("quarantine-stock-at-another-source-cell-cannot-cover-shortage",()=>
            Reject("INSUFFICIENT_ELIGIBLE",()=>Plan([line with{Quantity=1}],[a with{LocationId=11}],places:[locations[0],locations[1] with{IsQuarantine=true},locations[2],locations[3]])));
        Check("dispatch-keeps-native-active-and-quarantine-location-rules",()=>{
            Reject("LOCATION",()=>Plan(places:[locations[0] with{IsQuarantine=true},locations[1],locations[2],locations[3]]));
            Reject("LOCATION",()=>Plan(places:[locations[0],locations[1],locations[2] with{IsQuarantine=true},locations[3]]));
            Reject("LOCATION",()=>Plan(places:[locations[0],locations[1],locations[2] with{IsActive=false},locations[3]]));
            Reject("LOCATION",()=>Plan(doc:document with{FromWarehouseActive=false}));Reject("LOCATION",()=>Plan(doc:document with{ToWarehouseActive=false}));
            Reject("LOCATION",()=>Plan([line with{ProductActive=false}]));
        });
        Check("warehouse-local-expiry-day-and-exclusive-policy-are-rechecked",()=>{
            var last=a with{Lot=lotA with{ExpiryDate=day}};Assert(Plan([line with{Quantity=1}],[last]).WarehouseDate==day);
            Reject("INSUFFICIENT_ELIGIBLE",()=>Plan([line with{Quantity=1}],[last],rule:policy with{ExpiryDayInclusive=false}));
        });
        Check("FIFO-for-optional-expiry-does-not-turn-into-FEFO",()=>{
            var older=b with{ReceivedAt=arrived.AddDays(-1),Lot=lotB with{ExpiryDate=null}};
            Assert(Plan([line with{Quantity=1}],[a,older],expiry:new(){{5,false}}).Allocations.Single().Lot.LotId==2);
        });
        Check("opening-cohort-requires-explicit-approved-source-policy",()=>{
            Reject("INSUFFICIENT_ELIGIBLE",()=>Plan([line with{Quantity=1}],[a with{IsOpeningCohort=true}],rule:policy with{OpeningCohortFifoAllowed=false}));
            Assert(Plan([line with{Quantity=1}],[a with{IsOpeningCohort=true}]).Allocations.Single().IsOpeningCohort);
        });
        Check("unapproved-wrong-warehouse-and-invalid-zone-policy-fails-closed",()=>{
            foreach(var rule in new[]{policy with{PolicyApproved=false},policy with{WarehouseId=2},policy with{PolicyEvidence=" "},policy with{WindowsTimeZoneId="Invalid transfer zone 999"}})
                Reject("POLICY",()=>Plan(rule:rule));
        });
        Check("foreign-warehouse-or-SKU-cannot-inflate-source-availability",()=>{
            foreach(var balance in new[]{a with{WarehouseId=2},a with{Lot=lotA with{ProductId=6}}})
                Reject("INSUFFICIENT_ELIGIBLE",()=>Plan([line with{Quantity=1}],[balance]));
        });
        Check("same-warehouse-status-and-document-mismatches-are-not-reinterpreted",()=>{
            foreach(var doc in new[]{document with{FromWarehouseId=2},document with{Status="IN_TRANSIT"},document with{Status="CANCELLED"},document with{TransferId=0}})
                Reject("DOCUMENT",()=>Plan(doc:doc));
        });
        Check("complete-native-context-rejects-missing-duplicate-or-invalid-lines",()=>{
            Reject("SOURCE",()=>Plan([]));Reject("SOURCE",()=>Plan([line,line]));
            Reject("SOURCE",()=>Plan(Enumerable.Range(1,51).Select(x=>line with{TransferDetailId=x}).ToArray()));
            foreach(var row in new[]{line with{TransferId=8},line with{FromWarehouseId=2},line with{ToWarehouseId=1},line with{Quantity=0},line with{Quantity=.001m},line with{ToLocationId=10}})
                Reject("SOURCE",()=>Plan([row]));
        });
        Check("conflicting-tracking-or-activity-for-one-SKU-is-rejected",()=>{
            Reject("SOURCE",()=>Plan([line,line with{TransferDetailId=101,IsTracked=false}]));
            Reject("SOURCE",()=>Plan([line,line with{TransferDetailId=101,ProductActive=false}]));
        });
        Check("wrong-warehouse-or-duplicate-location-snapshot-is-rejected",()=>{
            Reject("SOURCE",()=>Plan(places:[locations[0],locations[1],locations[2] with{WarehouseId=1},locations[3]]));
            Reject("LOCATION",()=>Plan(places:[..locations,locations[0]]));
        });
        Check("physical-snapshot-needs-valid-rowversions-and-unique-balances",()=>{
            Reject("BALANCE_SNAPSHOT",()=>Plan(balances:[a,a]));
            foreach(var row in new[]{a with{BalanceVersion="bad"},a with{Quantity=-1},a with{Quantity=.001m},a with{LocationId=99}})
                Reject("BALANCE_SNAPSHOT",()=>Plan(balances:[row]));
        });
        Check("one-lot-key-cannot-carry-conflicting-metadata-across-cells",()=>
            Reject("BALANCE_SNAPSHOT",()=>Plan(balances:[a,a with{LocationId=11,Lot=lotA with{LotCode="CHANGED"}}])));
        Check("one-warehouse-lot-has-one-age-and-opening-cohort-across-cells",()=>{
            Reject("BALANCE_SNAPSHOT",()=>Plan(balances:[a,a with{LocationId=11,ReceivedAt=arrived.AddDays(-1)}]));
            Reject("BALANCE_SNAPSHOT",()=>Plan(balances:[a,a with{LocationId=11,IsOpeningCohort=true}]));
        });
        Check("invalid-lot-identities-do-not-enter-a-proposal",()=>{
            foreach(var lot in new[]{lotA with{LotCode=" "},lotA with{LotCode=new string('x',81)},lotA with{LotCode="__UNVERIFIED__"},lotA with{ManufactureDate=day.AddDays(5)}})
                Reject("BALANCE_SNAPSHOT",()=>Plan(balances:[a with{Lot=lot}]));
        });
        Check("base-unit-fractions-and-version-normalization-are-exact",()=>{
            var p=Plan([line with{Quantity=.04m}],[a with{Quantity=.03m},b with{Quantity=.01m}]);
            Assert(p.Allocations.Count==2&&p.Allocations.Sum(x=>x.Quantity)==.04m&&p.Allocations[0].BalanceVersion=="000000000000000A");
        });
        Check("multiple-native-rows-can-exceed-one-decimal18-row-in-aggregate",()=>{
            var p=Plan([line with{Quantity=max},line with{TransferDetailId=101,FromLocationId=11,Quantity=max}],
                [a with{Quantity=max},b with{LocationId=11,Quantity=max}]);Assert(p.Allocations.Sum(x=>x.Quantity)==max*2);
        });
        Check("mixed-native-document-does-not-invent-lots-for-untracked-SKU",()=>{
            var p=Plan([line,line with{TransferDetailId=101,ProductId=6,IsTracked=false}]);Assert(p.Allocations.Count==1&&p.Allocations.Single().Lot.ProductId==5);
            Assert(Plan([line with{IsTracked=false}],balances:[],expiry:new(),held:new()).Allocations.Count==0);
        });
        Check("canonical-proposals-are-read-only-and-do-not-mutate-inputs",()=>{
            TransferLotLine[] rows=[line with{Quantity=6},line with{TransferDetailId=101,Quantity=6}];var forward=Plan(rows);var reverse=Plan(rows.Reverse().ToArray(),[b,a]);
            Assert(forward.Allocations.SequenceEqual(reverse.Allocations)&&forward.SuggestedPicks.SequenceEqual(reverse.SuggestedPicks)
                &&a.Quantity==10&&b.Quantity==8&&line.Quantity==10&&((IList<TransferLotDispatchAllocation>)forward.Allocations).IsReadOnly);
        });
        Console.WriteLine($"Transfer dispatch logic: {passed}/{passed}; no SQL, activation or T06 acceptance claim.");return 0;
    }
}
