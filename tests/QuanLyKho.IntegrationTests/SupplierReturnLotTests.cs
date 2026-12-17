using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class SupplierReturnLotTests
{
    public static int Run()
    {
        int passed=0;
        var now=new DateTimeOffset(2026,11,28,23,30,0,TimeSpan.Zero);
        var policy=new WarehouseLotPolicy(10,"SE Asia Standard Time",true,true,true,"SYNTHETIC TEST POLICY ONLY");
        string version="ABCDEF0000000001";
        SupplierReturnLotSource source=new(1,10,20,30,40,51,4);
        SupplierReturnLotReceipt receipt=new(100,20,30,10,40,50,51,100,96,4);
        SupplierReturnLotOrigin a=new(100,20,30,10,40,60,50,51,40,1,0),b=new(100,20,30,10,40,61,50,51,56,3,0);
        SupplierReturnLotBalance Balance(int lot,int location,decimal quantity,bool quarantine=false,DateOnly? expiry=null)=>
            new(new(lot,10,location,40,quantity,expiry??new(2026,12,31),IsQuarantine:quarantine),version,now.AddDays(-3));
        SupplierReturnLotBalance[] balances=[Balance(60,50,40),Balance(61,50,56),Balance(60,51,1,true),Balance(61,51,3,true)];
        SupplierReturnLotInput Input(int line=1,int lot=60,decimal quantity=1,long posting=100,string? v=null)=>new(line,posting,lot,quantity,v??version);
        SupplierReturnLotInput[] inputs=[Input(),Input(lot:61,quantity:3)];
        SupplierReturnLotPlan Plan(SupplierReturnLotSource[]? s=null,SupplierReturnLotReceipt[]? r=null,SupplierReturnLotOrigin[]? o=null,
            SupplierReturnLotInput[]? i=null,SupplierReturnLotBalance[]? stocks=null,Dictionary<int,bool>? expiry=null,Dictionary<int,decimal>? held=null,
            WarehouseLotPolicy? p=null,DateTimeOffset? instant=null)=>SupplierReturnLotPlanner.Plan(p??policy,instant??now,s??[source],r??[receipt],o??[a,b],
                i??inputs,stocks??balances,expiry??new(){{40,true}},held??new(){{40,96}});
        SupplierReturnLotReceipt goodReceipt=receipt with{BaseQuantity=10,GoodQuantity=10,BadQuantity=0,QuarantineLocationId=null};
        SupplierReturnLotOrigin goodA=a with{GoodQuantity=6,BadQuantity=0,QuarantineLocationId=null},goodB=b with{GoodQuantity=4,BadQuantity=0,QuarantineLocationId=null};
        SupplierReturnLotBalance[] goodBalances=[Balance(60,50,6),Balance(61,50,4)];
        SupplierReturnLotPlan Good(decimal quantity=2,int lot=60,SupplierReturnLotBalance[]? stocks=null,decimal held=0,WarehouseLotPolicy? p=null,
            DateTimeOffset? instant=null)=>Plan([source with{LocationId=50,Quantity=quantity}],[goodReceipt],[goodA,goodB],
                [Input(lot:lot,quantity:quantity)],stocks??goodBalances,held:new(){{40,held}},p:p,instant:instant);
        void Assert(bool ok){if(!ok)throw new Exception("Supplier return lot contract failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-SUPPLIER-RETURN-{++passed:D2} {name}");}
        void Reject(string code,Action action)
        {
            try{action();}catch(SupplierReturnLotValidationException error)when(error.Code==code){return;}
            throw new Exception($"Expected supplier return rejection {code}.");
        }
        Check("T04-proposal-returns-4-rejected-units-from-two-original-quarantine-lots",()=>
        {
            var plan=Plan();Assert(plan.Allocations.Count==2&&plan.Allocations.Sum(x=>x.Quantity)==4);
            Assert(plan.Allocations.All(x=>x.SourcePostingId==100&&x.ImportId==20&&x.ImportDetailId==30&&x.WarehouseId==10
                &&x.ProductId==40&&x.LocationId==51&&x.FromRejected&&x.BalanceVersion==version));
            var impact=plan.HoldImpacts.Single();Assert(impact.EligibleBefore==96&&impact.EligibleReturned==0&&impact.EligibleAfter==96&&impact.ProtectedHeld==96);
        });
        Check("Partial-return-uses-remaining-bad-quantity-of-that-lot",()=>
            Assert(Plan([source with{Quantity=2}],o:[a,b with{ReturnedQuantity=2}],i:[Input(),Input(lot:61,quantity:1)]).Allocations.Sum(x=>x.Quantity)==2));
        Check("Cannot-reuse-previously-returned-rejected-quantity",()=>
            Reject("OVER_RETURN",()=>Plan(o:[a,b with{ReturnedQuantity=1}])));
        Check("Shared-origin-limit-combines-all-native-return-lines",()=>
            Reject("OVER_RETURN",()=>Plan([source with{Quantity=.75m},source with{PurchaseReturnDetailId=2,Quantity=.5m}],
                i:[Input(quantity:.75m),Input(line:2,quantity:.5m)])));
        Check("Shared-origin-can-be-split-within-remaining-limit",()=>
            Assert(Plan([source with{Quantity=.75m},source with{PurchaseReturnDetailId=2,Quantity=.25m}],
                i:[Input(quantity:.75m),Input(line:2,quantity:.25m)]).Allocations.Sum(x=>x.Quantity)==1));
        Check("Rejected-origin-cannot-borrow-good-units-of-same-lot",()=>
            Reject("OVER_RETURN",()=>Plan([source with{Quantity=2}],i:[Input(quantity:2)])));
        Check("Good-only-lot-in-mixed-quality-receipt-is-not-returnable-as-bad",()=>
            Reject("OVER_RETURN",()=>Plan([source with{Quantity=1}],o:[a with{GoodQuantity=41,BadQuantity=0},b with{GoodQuantity=55,BadQuantity=4}],i:[Input()])));
        Check("Fully-returned-source-lot-rejected",()=>
            Reject("OVER_RETURN",()=>Plan([source with{Quantity=.01m}],o:[a with{ReturnedQuantity=1},b],i:[Input(quantity:.01m)])));
        Check("Rejected-goods-require-original-quarantine-location",()=>
        {
            foreach(int location in new[]{50,52})Reject("SOURCE_LOCATION",()=>Plan([source with{LocationId=location}]));
            Reject("BALANCE",()=>Plan(stocks:[balances[0],balances[1],balances[2] with{Lot=balances[2].Lot with{IsQuarantine=false}},balances[3]]));
        });
        Check("Inactive-or-unverified-source-balance-rejected",()=>
        {
            Reject("BALANCE",()=>Plan(stocks:[balances[0],balances[1],balances[2] with{Lot=balances[2].Lot with{IsActive=false}},balances[3]]));
            Reject("BALANCE",()=>Plan(stocks:[balances[0],balances[1],balances[2] with{Lot=balances[2].Lot with{IsVerified=false}},balances[3]]));
        });
        Check("Native-good-only-receipt-retains-existing-return-rule",()=>
        {
            var plan=Good();Assert(plan.Allocations.Single().FromRejected==false&&plan.HoldImpacts.Single().EligibleAfter==8);
        });
        Check("Good-only-origin-may-return-from-another-active-location",()=>
        {
            var plan=Plan([source with{LocationId=52,Quantity=2}],[goodReceipt],[goodA,goodB],[Input(quantity:2)],
                [Balance(60,52,6),Balance(61,50,4)],held:new(){{40,8}});
            Assert(plan.Allocations.Single().LocationId==52&&plan.HoldImpacts.Single().EligibleAfter==8);
        });
        Check("Supplier-return-keeps-selected-original-lot-without-FEFO-substitution",()=>
            Assert(Good(lot:61).Allocations.Single().LotId==61));
        Check("Physical-limit-combines-lines-not-only-origin-cap",()=>
            Reject("INSUFFICIENT_BALANCE",()=>Plan([source with{LocationId=50,Quantity=3},source with{PurchaseReturnDetailId=2,LocationId=50,Quantity=2}],
                [goodReceipt],[goodA,goodB],[Input(quantity:3),Input(line:2,quantity:2)],
                [Balance(60,50,4),Balance(61,50,4)],held:new(){{40,0}})));
        Check("Same-physical-lot-cannot-be-double-spent-via-two-import-lines",()=>
        {
            var second=goodReceipt with{ImportDetailId=31,BaseQuantity=6,GoodQuantity=6};
            var secondOrigin=goodA with{ImportDetailId=31};
            Reject("INSUFFICIENT_BALANCE",()=>Plan([source with{LocationId=50,Quantity=3},source with{PurchaseReturnDetailId=2,ImportDetailId=31,LocationId=50,Quantity=3}],
                [goodReceipt,second],[goodA,goodB,secondOrigin],[Input(quantity:3),Input(line:2,quantity:3)],
                [Balance(60,50,5),Balance(61,50,4)],held:new(){{40,0}}));
        });
        Check("Saleable-return-cannot-consume-sales-holds",()=>Reject("HOLDS",()=>Good(held:9)));
        Check("Saleable-return-may-leave-exactly-the-held-quantity",()=>Assert(Good(held:8).HoldImpacts.Single().EligibleAfter==8));
        Check("Expired-return-does-not-reduce-existing-eligible-holds",()=>
        {
            var plan=Good(stocks:[Balance(60,50,6,expiry:new(2026,11,28)),Balance(61,50,4)],held:5);
            Assert(plan.HoldImpacts.Single().EligibleBefore==4&&plan.HoldImpacts.Single().EligibleReturned==0&&plan.HoldImpacts.Single().EligibleAfter==4);
        });
        Check("Quarantine-return-allowed-with-pre-existing-eligibility-deficit",()=>
            Assert(Plan(held:new(){{40,97}}).HoldImpacts.Single().EligibleReturned==0));
        Check("Moved-good-stock-can-remain-quarantined-on-supplier-return",()=>
        {
            var plan=Plan([source with{Quantity=2}],[goodReceipt],[goodA,goodB],[Input(quantity:2)],
                [Balance(60,51,6,true),Balance(61,50,4)],held:new(){{40,5}});
            Assert(!plan.Allocations.Single().FromRejected&&plan.HoldImpacts.Single().EligibleReturned==0);
        });
        Check("Warehouse-local-day-and-expiry-day-rule-change-held-impact",()=>
        {
            SupplierReturnLotBalance[] stock=[Balance(60,50,6,expiry:new(2026,11,29)),Balance(61,50,4)];
            Reject("HOLDS",()=>Good(stocks:stock,held:9));
            var plan=Good(stocks:stock,held:9,p:policy with{ExpiryDayInclusive=false});
            Assert(plan.WarehouseDate==new DateOnly(2026,11,29)&&plan.HoldImpacts.Single().EligibleBefore==4&&plan.HoldImpacts.Single().EligibleReturned==0);
        });
        Check("Next-local-day-recomputes-expiry-without-machine-clock",()=>
        {
            SupplierReturnLotBalance[] stock=[Balance(60,50,6,expiry:new(2026,11,29)),Balance(61,50,4)];
            Assert(Good(stocks:stock,held:5,instant:now.AddDays(1)).WarehouseDate==new DateOnly(2026,11,30));
        });
        Check("Opening-cohort-approval-affects-eligible-impact",()=>
        {
            var stock=new[]{goodBalances[0] with{IsOpeningCohort=true},goodBalances[1]};
            Reject("HOLDS",()=>Good(stocks:stock,held:9));
            Assert(Good(stocks:stock,held:9,p:policy with{OpeningCohortFifoAllowed=false}).HoldImpacts.Single().EligibleReturned==0);
        });
        Check("Missing-warehouse-age-cannot-inflate-eligible-stock",()=>
        {
            var stock=new[]{goodBalances[0] with{ReceivedAt=null},goodBalances[1]};
            Reject("HOLDS",()=>Good(lot:61,stocks:stock,held:4));
            Assert(Good(stocks:stock,held:5).HoldImpacts.Single().EligibleReturned==0);
        });
        Check("Other-warehouse-or-SKU-stock-cannot-subsidize-sales-holds",()=>
        {
            foreach(var foreign in new[]{Balance(62,52,1000) with{Lot=Balance(62,52,1000).Lot with{WarehouseId=11}},
                Balance(62,52,1000) with{Lot=Balance(62,52,1000).Lot with{ProductId=41}}})
                Reject("HOLDS",()=>Good(stocks:[..goodBalances,foreign],held:9));
        });
        Check("Unapproved-invalid-zone-and-empty-evidence-policy-rejected",()=>
        {
            foreach(var p in new[]{policy with{PolicyApproved=false},policy with{PolicyEvidence=" "},policy with{WindowsTimeZoneId="invalid/test"},policy with{WarehouseId=0}})
                Reject("POLICY",()=>Plan(p:p));
        });
        Check("Missing-or-invalid-held-and-expiry-snapshots-rejected",()=>
        {
            Reject("POLICY",()=>Plan(expiry:[]));Reject("POLICY",()=>Plan(held:[]));
            foreach(decimal held in new[]{-.01m,.001m,100000000000000000000000000m})Reject("POLICY",()=>Plan(held:new(){{40,held}}));
        });
        Check("Rowversion-must-match-even-if-physical-quantity-still-sufficient",()=>
        {
            foreach(string v in new[]{"",new string('G',16),"ABCDEF0000000002",new string('A',15)})Reject("STALE_BALANCE",()=>Plan(i:[Input(v:v),inputs[1]]));
            Assert(Plan(i:[Input(v:version.ToLowerInvariant()),inputs[1]]).Allocations[0].BalanceVersion==version);
        });
        Check("Unknown-original-posting-and-lot-rejected",()=>
        {
            Reject("ORIGIN",()=>Plan(i:[Input(posting:101),inputs[1]]));
            Reject("ORIGIN",()=>Plan(i:[Input(lot:99),inputs[1]]));
        });
        Check("Origin-snapshot-cannot-change-document-line-warehouse-SKU-or-location",()=>
        {
            foreach(var origin in new[]{a with{ImportId=21},a with{ImportDetailId=31},a with{PostingId=101},a with{WarehouseId=11},
                a with{ProductId=41},a with{GoodLocationId=52},a with{QuarantineLocationId=52},a with{LotId=0}})
                Reject("ORIGIN_SNAPSHOT",()=>Plan(o:[origin,b]));
        });
        Check("Incomplete-or-contradictory-lot-ledger-cannot-hide-rejected-pool",()=>
        {
            Reject("ORIGIN_SNAPSHOT",()=>Plan(o:[a]));
            Reject("ORIGIN_SNAPSHOT",()=>Plan(o:[a with{BadQuantity=0},b]));
            Reject("ORIGIN_SNAPSHOT",()=>Plan(o:[a with{GoodQuantity=39},b]));
        });
        Check("Invalid-prior-returns-and-zero-source-lot-rejected",()=>
        {
            foreach(var origin in new[]{a with{ReturnedQuantity=-1},a with{ReturnedQuantity=2},a with{ReturnedQuantity=.001m},
                a with{GoodQuantity=0,BadQuantity=0},a with{BadQuantity=-1}})
                Reject("ORIGIN_SNAPSHOT",()=>Plan(o:[origin,b]));
        });
        Check("Native-receipt-totals-quarantine-and-source-context-validated",()=>
        {
            foreach(var r in new[]{receipt with{BaseQuantity=99},receipt with{BadQuantity=-1},receipt with{QuarantineLocationId=null},
                receipt with{WarehouseId=11},receipt with{ImportId=21},receipt with{PostingId=0},receipt with{GoodLocationId=0}})
                Reject("RECEIPT_SNAPSHOT",()=>Plan(r:[r]));
            Reject("SOURCE",()=>Plan(r:[]));Reject("SOURCE",()=>Plan(r:[receipt with{ProductId=41}]));
            Reject("SOURCE",()=>Plan([source,source with{PurchaseReturnDetailId=2,ImportId=21}]));
        });
        Check("Native-return-identity-scope-and-base-quantity-validated",()=>
        {
            foreach(var s in new[]{source with{WarehouseId=11},source with{PurchaseReturnDetailId=0},source with{LocationId=0},
                source with{Quantity=0},source with{Quantity=-1},source with{Quantity=.001m},source with{ProductId=0}})
                Reject("SOURCE",()=>Plan([s]));
        });
        Check("Each-line-total-matches-without-cross-line-offset",()=>
        {
            Reject("TOTAL",()=>Plan(i:[Input()]));
            Reject("TOTAL",()=>Plan([source with{Quantity=2},source with{PurchaseReturnDetailId=2,Quantity=2}],
                i:[Input(),Input(line:2,lot:61,quantity:3)]));
        });
        Check("Duplicate-source-receipt-origin-balance-and-allocation-rejected",()=>
        {
            Reject("SOURCE",()=>Plan([source,source]));Reject("RECEIPT_SNAPSHOT",()=>Plan(r:[receipt,receipt]));
            Reject("ORIGIN_SNAPSHOT",()=>Plan(o:[a,a,b]));Reject("BALANCE_SNAPSHOT",()=>Plan(stocks:[..balances,balances[0]]));
            Reject("DUPLICATE",()=>Plan(i:[Input(quantity:.5m),Input(quantity:.5m),inputs[1]]));
        });
        Check("Foreign-stock-cannot-satisfy-current-warehouse-or-SKU-quantity",()=>
        {
            Reject("BALANCE",()=>Plan(stocks:[balances[2] with{Lot=balances[2].Lot with{WarehouseId=11}},balances[3]]));
            Reject("BALANCE",()=>Plan(stocks:[balances[2] with{Lot=balances[2].Lot with{ProductId=41}},balances[3]]));
        });
        Check("Invalid-physical-amount-and-snapshot-version-rejected",()=>
        {
            foreach(decimal qty in new[]{-.01m,.001m,10000000000000000m})
                Reject("BALANCE_SNAPSHOT",()=>Plan(stocks:[balances[2] with{Lot=balances[2].Lot with{Available=qty}},balances[3]]));
            Reject("BALANCE_SNAPSHOT",()=>Plan(stocks:[balances[2] with{BalanceVersion=""},balances[3]]));
        });
        Check("Unknown-input-line-and-invalid-line-quantity-rejected",()=>
        {
            Reject("SOURCE",()=>Plan(i:[Input(line:99)]));
            foreach(decimal qty in new[]{0m,-1m,.001m,10000000000000000m})Reject("QUANTITY",()=>Plan(i:[Input(quantity:qty)]));
        });
        Check("Fractional-rejected-return-keeps-base-precision",()=>
        {
            var r=receipt with{BaseQuantity=1,GoodQuantity=.96m,BadQuantity=.04m};
            var plan=Plan([source with{Quantity=.04m}],[r],[a with{GoodQuantity=.40m,BadQuantity=.01m},b with{GoodQuantity=.56m,BadQuantity=.03m}],
                [Input(quantity:.01m),Input(lot:61,quantity:.03m)],
                [Balance(60,50,.40m),Balance(61,50,.56m),Balance(60,51,.01m,true),Balance(61,51,.03m,true)],held:new(){{40,.96m}});
            Assert(plan.Allocations.Sum(x=>x.Quantity)==.04m&&plan.HoldImpacts.Single().EligibleAfter==.96m);
        });
        Check("Aggregate-saleable-and-held-totals-can-exceed-one-native-line",()=>
        {
            decimal max=9999999999999999.99m;
            var plan=Good(quantity:1,stocks:[Balance(60,50,max),Balance(61,50,max)],held:2*max-1);
            Assert(plan.HoldImpacts.Single().EligibleAfter==2*max-1&&plan.HoldImpacts.Single().ProtectedHeld==2*max-1);
        });
        Check("Empty-and-oversized-requests-fail-before-partial-proposal",()=>
        {
            Reject("SCOPE",()=>Plan(s:[]));Reject("SCOPE",()=>Plan(i:[]));
            Reject("SCOPE",()=>Plan(s:Enumerable.Repeat(source,51).ToArray()));Reject("SCOPE",()=>Plan(i:Enumerable.Repeat(inputs[0],501).ToArray()));
        });
        Check("Stable-read-only-output-does-not-mutate-inputs-or-holds",()=>
        {
            var original=inputs.Reverse().ToArray();var held=new Dictionary<int,decimal>{{40,96}};var plan=Plan(i:original,held:held);
            Assert(plan.Allocations.SequenceEqual(Plan().Allocations)&&held[40]==96&&original[0].LotId==61);
            original[0]=Input(lot:99);Assert(plan.Allocations[1].LotId==61);
            Assert(((ICollection<SupplierReturnLotAllocation>)plan.Allocations).IsReadOnly&&((ICollection<SupplierReturnLotHoldImpact>)plan.HoldImpacts).IsReadOnly);
        });
        Check("Null-rows-and-null-collections-fail-closed",()=>
        {
            Reject("SOURCE",()=>Plan(s:[null!]));Reject("RECEIPT_SNAPSHOT",()=>Plan(r:[null!]));
            Reject("ORIGIN_SNAPSHOT",()=>Plan(o:[null!]));Reject("SOURCE",()=>Plan(i:[null!]));Reject("BALANCE_SNAPSHOT",()=>Plan(stocks:[null!]));
            int rejected=0;
            try{SupplierReturnLotPlanner.Plan(policy,now,null!,[receipt],[a,b],inputs,balances,new Dictionary<int,bool>{{40,true}},new Dictionary<int,decimal>{{40,96}});}catch(ArgumentNullException){rejected++;}
            try{SupplierReturnLotPlanner.Plan(policy,now,[source],null!,[a,b],inputs,balances,new Dictionary<int,bool>{{40,true}},new Dictionary<int,decimal>{{40,96}});}catch(ArgumentNullException){rejected++;}
            Assert(rejected==2);
        });
        Console.WriteLine($"Supplier return lot planner tests: {passed}/{passed}. Pure proposal tests only; not SQL, T04 acceptance, reservations, posting, authorization or UI execution.");
        return 0;
    }
}
