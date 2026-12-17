using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class TransferLotMoveTests
{
    public static int Run()
    {
        int passed=0;const decimal max=9999999999999999.99m;
        var now=new DateTimeOffset(2026,11,29,18,0,0,TimeSpan.Zero);var day=new DateOnly(2026,11,30);var arrived=now.AddDays(-20);
        var document=new TransferLotDocument(7,1,1,"APPROVED");
        var policy=new WarehouseLotPolicy(1,"SE Asia Standard Time",true,true,true,"SYNTHETIC internal move; not PO acceptance");
        var line=new TransferLotLine(100,7,5,1,10,1,11,6);
        TransferLotLocation[] locations=[new(10,1,false),new(11,1,false),new(12,1,true),new(13,1,true)];
        var lot=new LotReceiptIdentity(1,5,"A",day.AddDays(-60),day.AddDays(1));var lotB=lot with{LotId=2,LotCode="B"};
        var a=new TransferLotBalance(lot,1,10,10,"000000000000000a",arrived);var b=new TransferLotBalance(lotB,1,10,8,"000000000000000b",arrived);
        TransferLotMovePlan Plan(TransferLotLine[]? rows=null,TransferLotMoveInput[]? input=null,TransferLotBalance[]? balances=null,
            TransferLotLocation[]? places=null,TransferLotDocument? doc=null,WarehouseLotPolicy? rule=null,
            Dictionary<int,bool>? expiry=null,Dictionary<int,decimal>? held=null)
            =>TransferLotPlanner.PlanMove(doc??document,rule??policy,now,rows??[line],places??locations,balances??[a,b],input??[new(100,1,6,"000000000000000A")],
                expiry??new(){{5,true}},held??new(){{5,0}});
        void Assert(bool ok){if(!ok)throw new Exception("Internal lot move assertion failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-TRANSFER-MOVE-{++passed:D2} {name}");}
        void Reject(string code,Action action){try{action();}catch(TransferLotValidationException e)when(e.Code==code){return;}throw new Exception("Expected internal lot move rejection "+code);}
        Check("ordinary-location-move-preserves-lot-key-and-warehouse-total",()=>{
            var p=Plan();var source=p.BalanceDeltas.Single(x=>x.LocationId==10);var destination=p.BalanceDeltas.Single(x=>x.LocationId==11);
            Assert(p.Allocations.Single().Lot==lot&&p.Allocations.Single().Quantity==6&&source.AfterQuantity==4&&destination.AfterQuantity==6
                &&destination.BalanceVersion is null&&p.HoldImpacts.Single().EligibleBefore==18&&p.HoldImpacts.Single().EligibleAfter==18&&p.WarehouseDate==day);
        });
        Check("one-native-move-can-carry-multiple-existing-lots",()=>{
            var p=Plan([line with{Quantity=12}],[new(100,1,10,a.BalanceVersion),new(100,2,2,b.BalanceVersion)]);
            Assert(p.Allocations.Count==2&&p.BalanceDeltas.Where(x=>x.LocationId==11).Sum(x=>x.AfterQuantity)==12);
        });
        Check("multiple-native-lines-share-one-source-lot-without-double-spend",()=>{
            var p=Plan([line,line with{TransferDetailId=101,Quantity=4}],[new(100,1,6,a.BalanceVersion),new(101,1,4,a.BalanceVersion)]);
            Assert(p.Allocations.Count==2&&p.BalanceDeltas.Single(x=>x.LocationId==10).AfterQuantity==0);
            Reject("INSUFFICIENT_BALANCE",()=>Plan([line,line with{TransferDetailId=101,Quantity=5}],[new(100,1,6,a.BalanceVersion),new(101,1,5,a.BalanceVersion)]));
        });
        Check("planned-inflow-cannot-finance-outflow-from-an-empty-source",()=>{
            TransferLotLine[] rows=[line,line with{TransferDetailId=101,FromLocationId=11,ToLocationId=12}];
            Reject("INSUFFICIENT_BALANCE",()=>Plan(rows,[new(100,1,6,a.BalanceVersion),new(101,1,6,"000000000000000C")],
                [a,a with{LocationId=11,Quantity=0,BalanceVersion="000000000000000C"}]));
        });
        Check("chained-move-may-spend-only-stock-already-at-each-source",()=>{
            var p=Plan([line,line with{TransferDetailId=101,FromLocationId=11,ToLocationId=12,Quantity=5}],
                [new(100,1,6,a.BalanceVersion),new(101,1,5,"000000000000000C")],[a,a with{LocationId=11,Quantity=5,BalanceVersion="000000000000000C"}]);
            Assert(p.BalanceDeltas.Single(x=>x.LocationId==11).AfterQuantity==6&&p.BalanceDeltas.Single(x=>x.LocationId==12).AfterQuantity==5
                &&p.HoldImpacts.Single().EligibleBefore==15&&p.HoldImpacts.Single().EligibleAfter==10);
        });
        Check("opposite-real-moves-retain-audit-even-when-net-quantities-are-zero",()=>{
            var p=Plan([line with{Quantity=5},line with{TransferDetailId=101,FromLocationId=11,ToLocationId=10,Quantity=5}],
                [new(100,1,5,a.BalanceVersion),new(101,1,5,"000000000000000C")],[a,a with{LocationId=11,Quantity=5,BalanceVersion="000000000000000C"}]);
            Assert(p.Allocations.Count==2&&p.BalanceDeltas.Count==2&&p.BalanceDeltas.All(x=>x.OutQuantity==5&&x.InQuantity==5)
                &&p.BalanceDeltas.Single(x=>x.LocationId==10).AfterQuantity==10&&p.BalanceDeltas.Single(x=>x.LocationId==11).AfterQuantity==5);
        });
        Check("quarantine-to-ordinary-remains-blocked-by-native-business-rule",()=>
            Reject("LOCATION",()=>Plan([line with{FromLocationId=12,ToLocationId=11}],balances:[a with{LocationId=12}])));
        Check("quarantine-to-quarantine-retains-expired-stock-and-lot-identity",()=>{
            var expired=a with{LocationId=12,Lot=lot with{ExpiryDate=day.AddDays(-1)}};
            var p=Plan([line with{FromLocationId=12,ToLocationId=13}],balances:[expired],held:new(){{5,20}});
            Assert(p.Allocations.Single().Lot==expired.Lot&&p.BalanceDeltas.Single(x=>x.LocationId==13).AfterQuantity==6&&p.HoldImpacts.Single().EligibleAfter==0);
        });
        Check("moving-saleable-stock-into-quarantine-protects-all-held-units",()=>{
            var p=Plan([line with{ToLocationId=12}],held:new(){{5,12}});Assert(p.HoldImpacts.Single().EligibleBefore==18&&p.HoldImpacts.Single().EligibleAfter==12);
            Reject("HOLDS",()=>Plan([line with{ToLocationId=12}],held:new(){{5,13}}));
        });
        Check("ordinary-to-ordinary-move-does-not-worsen-existing-hold-shortage",()=>
            Assert(Plan(held:new(){{5,20}}).HoldImpacts.Single().EligibleAfter==18));
        Check("expired-stock-can-be-moved-to-quarantine-without-consuming-eligible-holds",()=>{
            var p=Plan([line with{ToLocationId=12}],balances:[a with{Lot=lot with{ExpiryDate=day.AddDays(-1)}},b],held:new(){{5,20}});
            Assert(p.HoldImpacts.Single().EligibleBefore==8&&p.HoldImpacts.Single().EligibleAfter==8&&p.Allocations.Single().Lot.LotId==1);
        });
        Check("unknown-opening-stock-remains-unverified-after-physical-move",()=>{
            var unknown=a with{Lot=new(1,5,"__UNVERIFIED__",null,null,false),ReceivedAt=null};
            var p=Plan([line with{ToLocationId=12}],balances:[unknown],held:new(){{5,99}});
            Assert(!p.Allocations.Single().Lot.IsVerified&&p.Allocations.Single().Lot.LotCode=="__UNVERIFIED__"&&unknown.ReceivedAt is null
                &&p.HoldImpacts.Single().EligibleBefore==0&&p.HoldImpacts.Single().EligibleAfter==0);
        });
        Check("unknown-future-age-or-disallowed-cohort-never-inflates-eligibility",()=>{
            foreach(var balance in new[]{a with{ReceivedAt=null},a with{ReceivedAt=now.AddDays(1)},a with{IsOpeningCohort=true},a with{Lot=lot with{ManufactureDate=day.AddDays(1)}}})
            {
                var p=Plan([line with{ToLocationId=12}],balances:[balance],rule:policy with{OpeningCohortFifoAllowed=false},held:new(){{5,10}});
                Assert(p.HoldImpacts.Single().EligibleBefore==0&&p.HoldImpacts.Single().EligibleAfter==0);
            }
        });
        Check("warehouse-local-expiry-policy-changes-hold-impact-not-physical-identity",()=>{
            var last=a with{Lot=lot with{ExpiryDate=day}};
            Reject("HOLDS",()=>Plan([line with{ToLocationId=12}],balances:[last,b],held:new(){{5,13}}));
            var p=Plan([line with{ToLocationId=12}],balances:[last,b],rule:policy with{ExpiryDayInclusive=false},held:new(){{5,13}});
            Assert(p.HoldImpacts.Single().EligibleBefore==8&&p.HoldImpacts.Single().EligibleAfter==8);
        });
        Check("inactive-SKU-warehouse-or-location-stays-blocked",()=>{
            Reject("LOCATION",()=>Plan([line with{ProductActive=false}]));Reject("LOCATION",()=>Plan(doc:document with{FromWarehouseActive=false}));
            Reject("LOCATION",()=>Plan(doc:document with{ToWarehouseActive=false}));
            Reject("LOCATION",()=>Plan(places:[locations[0],locations[1] with{IsActive=false},locations[2],locations[3]]));
        });
        Check("internal-move-does-not-reinterpret-an-interwarehouse-or-closed-document",()=>{
            Reject("DOCUMENT",()=>Plan(doc:document with{ToWarehouseId=2}));Reject("DOCUMENT",()=>Plan(doc:document with{Status="IN_TRANSIT"}));
        });
        Check("native-line-context-remains-complete-and-unique",()=>{
            Reject("SOURCE",()=>Plan([line,line]));Reject("SOURCE",()=>Plan([line with{ToWarehouseId=2}]));
            Reject("SOURCE",()=>Plan([line with{ToLocationId=99}]));Reject("SOURCE",()=>Plan([line with{ToLocationId=10}]));
        });
        Check("lot-allocation-cannot-reference-foreign-or-untracked-lines",()=>{
            Reject("LOT_INPUT",()=>Plan(input:[new(101,1,6,a.BalanceVersion)]));
            Reject("LOT_INPUT",()=>Plan([line with{IsTracked=false}]));
        });
        Check("allocation-quantity-precision-and-uniqueness-are-enforced",()=>{
            Reject("QUANTITY",()=>Plan(input:[]));Reject("LOT_INPUT",()=>Plan(input:[new(100,1,3,a.BalanceVersion),new(100,1,3,a.BalanceVersion)]));
            foreach(decimal q in new[]{0m,-1m,.001m})Reject("LOT_INPUT",()=>Plan(input:[new(100,1,q,a.BalanceVersion)]));
        });
        Check("lot-totals-cannot-compensate-between-native-lines",()=>{
            Reject("TOTAL",()=>Plan(input:[new(100,1,5,a.BalanceVersion)]));
            Reject("TOTAL",()=>Plan([line,line with{TransferDetailId=101,Quantity=4}],[new(100,1,5,a.BalanceVersion),new(101,1,5,a.BalanceVersion)]));
        });
        Check("source-balance-and-stable-version-are-required",()=>{
            Reject("BALANCE",()=>Plan(balances:[]));Reject("BALANCE",()=>Plan(input:[new(100,2,6,b.BalanceVersion)],balances:[a]));
            Reject("BALANCE",()=>Plan(balances:[a with{IsActive=false}]));
            foreach(string version in new[]{"bad","000000000000000C"})Reject("STALE_BALANCE",()=>Plan(input:[new(100,1,6,version)]));
            Assert(Plan().Allocations.Single().SourceBalanceVersion=="000000000000000A");
        });
        Check("duplicate-or-contradictory-warehouse-age-snapshot-is-rejected",()=>{
            Reject("BALANCE_SNAPSHOT",()=>Plan(balances:[a,a]));
            Reject("BALANCE_SNAPSHOT",()=>Plan(balances:[a,a with{LocationId=11,ReceivedAt=arrived.AddDays(-1)}]));
        });
        Check("destination-lot-capacity-cannot-be-hidden-by-source-outflow",()=>
            Reject("DESTINATION_CAPACITY",()=>Plan(balances:[a,a with{LocationId=11,Quantity=max,BalanceVersion="000000000000000C"}])));
        Check("destination-cell-capacity-includes-other-lot-identities",()=>
            Reject("DESTINATION_CAPACITY",()=>Plan(balances:[a,b with{LocationId=11,Quantity=max}])));
        Check("exact-fractional-movement-does-not-round-or-receive-extra-stock",()=>{
            var p=Plan([line with{Quantity=.04m}],[new(100,1,.03m,a.BalanceVersion),new(100,2,.01m,b.BalanceVersion)],
                [a with{Quantity=.03m},b with{Quantity=.01m}]);
            Assert(p.BalanceDeltas.Where(x=>x.LocationId==11).Sum(x=>x.AfterQuantity)==.04m&&p.BalanceDeltas.Where(x=>x.LocationId==10).All(x=>x.AfterQuantity==0));
        });
        Check("maximum-row-can-move-between-empty-and-full-cells",()=>{
            var p=Plan([line with{Quantity=max}],[new(100,1,max,a.BalanceVersion)],[a with{Quantity=max}]);
            Assert(p.BalanceDeltas.Single(x=>x.LocationId==10).AfterQuantity==0&&p.BalanceDeltas.Single(x=>x.LocationId==11).AfterQuantity==max);
        });
        Check("mixed-and-untracked-only-documents-do-not-invent-lot-movements",()=>{
            var p=Plan([line,line with{TransferDetailId=101,ProductId=6,IsTracked=false}]);Assert(p.Allocations.Count==1&&p.HoldImpacts.Count==1);
            var untracked=Plan([line with{IsTracked=false}],[],[],expiry:new(),held:new());Assert(untracked.Allocations.Count==0&&untracked.BalanceDeltas.Count==0);
        });
        Check("policy-and-protected-holds-must-be-loaded-from-current-server-scope",()=>{
            Reject("POLICY",()=>Plan(rule:policy with{PolicyApproved=false}));Reject("POLICY",()=>Plan(rule:policy with{WarehouseId=2}));
            Reject("POLICY",()=>Plan(expiry:new()));Reject("POLICY",()=>Plan(held:new(){{5,.001m}}));
        });
        Check("canonical-read-only-result-preserves-input-quantities-and-lot-dates",()=>{
            TransferLotLine[] rows=[line,line with{TransferDetailId=101}];TransferLotMoveInput[] inputs=[new(100,1,6,a.BalanceVersion),new(101,2,6,b.BalanceVersion)];
            var forward=Plan(rows,inputs);var reverse=Plan(rows.Reverse().ToArray(),inputs.Reverse().ToArray(),[b,a]);
            Assert(forward.Allocations.SequenceEqual(reverse.Allocations)&&forward.BalanceDeltas.SequenceEqual(reverse.BalanceDeltas)&&forward.HoldImpacts.SequenceEqual(reverse.HoldImpacts)
                &&((IList<TransferLotMoveAllocation>)forward.Allocations).IsReadOnly&&((IList<TransferLotMoveDelta>)forward.BalanceDeltas).IsReadOnly
                &&((IList<TransferLotMoveHoldImpact>)forward.HoldImpacts).IsReadOnly&&a.Quantity==10&&b.Quantity==8&&a.ReceivedAt==arrived&&lot.ExpiryDate==day.AddDays(1));
        });
        Console.WriteLine($"Internal lot movement logic: {passed}/{passed}; native transaction, reservation hook and SQL remain unverified.");return 0;
    }
}
