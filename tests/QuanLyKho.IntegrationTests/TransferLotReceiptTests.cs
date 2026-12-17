using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class TransferLotReceiptTests
{
    public static int Run()
    {
        int passed=0;const decimal max=9999999999999999.99m;
        var now=new DateTimeOffset(2026,11,29,18,0,0,TimeSpan.Zero);var day=new DateOnly(2026,11,30);
        var document=new TransferLotDocument(7,1,2,"IN_TRANSIT");
        var policy=new WarehouseLotPolicy(2,"SE Asia Standard Time",true,true,true,"SYNTHETIC destination policy; not PO acceptance");
        var line=new TransferLotLine(100,7,5,1,10,2,20,10);var untracked=line with{TransferDetailId=101,ProductId=6,Quantity=7,IsTracked=false};
        TransferLotLocation[] locations=[new(10,1,false),new(11,1,false),new(20,2,false),new(21,2,false)];
        var lot=new LotReceiptIdentity(1,5,"A",day.AddDays(-60),day.AddDays(1));var lotB=lot with{LotId=2,LotCode="B"};
        var shipment=new TransferLotShipment(50,7,1,2,1,now.AddDays(-2));
        var origin=new TransferLotOrigin(1000,50,7,100,1,10,2,20,lot,10);
        var actor=new TransferLotReceiveAuthority(8,false,true,true,false);var manager=actor with{HasSourceWarehouse=true,CanConfirmLoss=true};
        var prior=new TransferLotSettlement(60,200,7,100,1000,5,1,9,0,9,now.AddHours(-1),null,"Prior synthetic partial receipt");
        var existing=new TransferLotBalance(lot,2,20,9,"000000000000000a",now.AddHours(-1));
        TransferLotNativeProgress[] waiting=[new(100,0,0,10)];TransferLotNativeProgress[] afterNine=[new(100,9,0,1)];
        TransferLotOrigin[] two=[origin with{Quantity=6},origin with{ShipmentItemId=1001,Lot=lotB,Quantity=4}];
        TransferLotReceiptPlan Plan(TransferLotNativeReceiveInput[]? native=null,TransferLotReceiveInput[]? input=null,
            TransferLotOrigin[]? source=null,TransferLotSettlement[]? history=null,TransferLotNativeProgress[]? progress=null,
            TransferLotLine[]? rows=null,TransferLotLocation[]? places=null,LotReceiptIdentity[]? lots=null,TransferLotBalance[]? destination=null,
            TransferLotDocument? doc=null,TransferLotShipment? dispatch=null,TransferLotReceiveAuthority? authority=null,WarehouseLotPolicy? rule=null,
            string? note="Synthetic partial receipt")
            =>TransferLotPlanner.PlanReceive(doc??document,rule??policy,now,rows??[line],places??locations,dispatch??shipment,source??[origin],history??[],progress??waiting,
                native??[new(100,9,0)],input??[new(1000,9,0)],lots??(source??[origin]).Select(x=>x.Lot).DistinctBy(x=>x.LotId).ToArray(),destination??[],authority??actor,note);
        void Assert(bool ok){if(!ok)throw new Exception("Transfer receipt assertion failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-TRANSFER-RECEIVE-{++passed:D2} {name}");}
        void Reject(string code,Action action){try{action();}catch(TransferLotValidationException e)when(e.Code==code){return;}throw new Exception("Expected transfer receipt rejection "+code);}
        Check("T06-proposal-receive-nine-of-ten-leaves-one-of-the-same-lot-in-transit",()=>{
            var p=Plan();var t=p.LotProgress.Single();Assert(p.DestinationDeltas.Single().Quantity==9&&p.DestinationDeltas.Single().LotId==1
                &&t.Shipped==10&&t.Received==9&&t.Lost==0&&t.Pending==1&&!p.IsComplete&&origin.Quantity==10&&document.Status=="IN_TRANSIT");
        });
        Check("later-receipt-settles-only-the-one-pending-unit",()=>{
            var p=Plan([new(100,1,0)],[new(1000,1,0)],history:[prior],progress:afterNine,destination:[existing],note:null);
            Assert(p.IsComplete&&p.LotProgress.Single().Received==10&&p.DestinationDeltas.Single().Quantity==1
                &&p.DestinationDeltas.Single().BalanceVersion=="000000000000000A"&&p.Allocations.Single().Origin.ShipmentItemId==1000);
        });
        Check("new-intent-cannot-receive-the-same-nine-units-again",()=>
            Reject("NATIVE_INPUT",()=>Plan(history:[prior],progress:afterNine,destination:[existing])));
        Check("full-receipt-keeps-stable-lot-key-and-records-current-arrival-instant",()=>{
            var p=Plan([new(100,10,0)],[new(1000,10,0)],note:null);var a=p.Allocations.Single();
            Assert(p.IsComplete&&a.Origin.Lot==lot&&a.ArrivalAtUtc==now&&a.ArrivalAtUtc!=shipment.ShippedAtUtc&&p.WarehouseDate==day);
        });
        Check("confirmed-loss-settles-transit-without-adding-destination-stock",()=>{
            var p=Plan([new(100,0,1)],[new(1000,0,1)],history:[prior],progress:afterNine,authority:manager,note:" lost in transit ");
            Assert(p.IsComplete&&p.DestinationDeltas.Count==0&&p.Allocations.Single().ArrivalAtUtc is null
                &&p.Allocations.Single().ExpectedDestinationBalanceVersion is null&&p.Allocations.Single().LossConfirmedByEmployeeId==8
                &&p.LotProgress.Single().Received==9&&p.LotProgress.Single().Lost==1&&p.LotProgress.Single().Pending==0&&p.Note=="lost in transit");
        });
        Check("partial-receipt-and-loss-use-separate-quantities",()=>{
            var p=Plan([new(100,8,1)],[new(1000,8,1)],authority:manager);
            Assert(p.DestinationDeltas.Single().Quantity==8&&p.LotProgress.Single().Lost==1&&p.LotProgress.Single().Pending==1&&!p.IsComplete);
        });
        Check("receiving-needs-current-destination-permission-and-employee",()=>{
            foreach(var denied in new[]{actor with{EmployeeId=0},actor with{HasDestinationWarehouse=false},actor with{CanReceive=false}})
                Reject("PERMISSION",()=>Plan(authority:denied));
        });
        Check("loss-requires-manager-and-both-warehouse-scopes",()=>{
            foreach(var denied in new[]{actor,manager with{HasSourceWarehouse=false},manager with{CanConfirmLoss=false}})
                Reject("LOSS_PERMISSION",()=>Plan([new(100,8,1)],[new(1000,8,1)],authority:denied));
        });
        Check("ordinary-destination-receiver-does-not-need-source-scope",()=>Assert(Plan(authority:actor with{HasSourceWarehouse=false}).ConfirmedByEmployeeId==8));
        Check("partial-or-loss-receipt-requires-a-bounded-nonblank-note",()=>{
            foreach(string? text in new string?[]{null," ",new('x',251)})Reject("NOTE",()=>Plan(note:text));
            Reject("NOTE",()=>Plan([new(100,9,1)],[new(1000,9,1)],authority:manager,note:null));
        });
        Check("omitted-untracked-line-still-makes-native-receipt-partial",()=>
            Reject("NOTE",()=>Plan([new(100,10,0)],[new(1000,10,0)],rows:[line,untracked],progress:[new(100,0,0,10),new(101,0,0,7)],note:null)));
        Check("mixed-document-can-complete-without-fabricating-untracked-lot-ledger",()=>{
            var p=Plan([new(100,10,0),new(101,7,0)],[new(1000,10,0)],rows:[line,untracked],progress:[new(100,0,0,10),new(101,0,0,7)],note:null);
            Assert(p.IsComplete&&p.Allocations.Count==1&&p.DestinationDeltas.Single().ProductId==5&&p.NativeProgress.Single(x=>x.TransferDetailId==101).Received==7);
        });
        Check("untracked-only-receipt-rechecks-and-retains-tracked-transit",()=>{
            var p=Plan([new(101,7,0)],[],rows:[line,untracked],progress:[new(100,0,0,10),new(101,0,0,7)]);
            Assert(!p.IsComplete&&p.Allocations.Count==0&&p.DestinationDeltas.Count==0&&p.LotProgress.Single().Pending==10);
        });
        Check("loss-on-an-untracked-native-line-also-needs-manager-authority",()=>
            Reject("LOSS_PERMISSION",()=>Plan([new(101,0,1)],[],rows:[line,untracked],progress:[new(100,0,0,10),new(101,0,0,7)])));
        Check("dispatch-header-provenance-and-time-are-not-inferred",()=>{
            foreach(var ship in new[]{shipment with{PostingId=0},shipment with{TransferId=8},shipment with{FromWarehouseId=3},shipment with{ToWarehouseId=3},
                shipment with{EmployeeId=0},shipment with{ShippedAtUtc=now.AddTicks(1)}})Reject("SHIPMENT",()=>Plan(dispatch:ship));
        });
        Check("receipt-cannot-reinterpret-an-approved-completed-or-internal-transfer",()=>{
            foreach(var doc in new[]{document with{Status="APPROVED"},document with{Status="COMPLETED"},document with{ToWarehouseId=1}})
                Reject("DOCUMENT",()=>Plan(doc:doc));
        });
        Check("missing-or-incomplete-lot-dispatch-is-a-legacy-blocker",()=>{
            Reject("LEGACY_PROVENANCE",()=>Plan(source:[]));Reject("LEGACY_PROVENANCE",()=>Plan(source:[origin with{Quantity=9}]));
        });
        Check("origin-must-match-frozen-native-context-and-unique-lot-line",()=>{
            Reject("ORIGIN",()=>Plan(source:[origin,origin]));
            foreach(var o in new[]{origin with{PostingId=51},origin with{TransferId=8},origin with{TransferDetailId=101},origin with{FromLocationId=11},
                origin with{ToLocationId=21},origin with{FromWarehouseId=3},origin with{Lot=lot with{ProductId=6}}})Reject("ORIGIN",()=>Plan(source:[o]));
            Reject("ORIGIN",()=>Plan(rows:[line with{IsTracked=false}]));
        });
        Check("unverified-dispatch-cannot-be-invented-for-old-transit",()=>
            Reject("ORIGIN",()=>Plan(source:[origin with{Lot=new(1,5,"__UNVERIFIED__",null,null,false)}])));
        Check("current-lot-identity-must-match-shipped-code-SKU-and-dates",()=>{
            Reject("LOT_METADATA",()=>Plan(lots:[]));Reject("LOT_METADATA",()=>Plan(lots:[lot,lot]));
            foreach(var current in new[]{lot with{LotCode="RENAMED"},lot with{ProductId=6},lot with{ManufactureDate=day.AddDays(-59)},lot with{ExpiryDate=day.AddDays(2)}})
                Reject("LOT_METADATA",()=>Plan(lots:[current]));
        });
        Check("expiry-during-transit-does-not-erase-the-physical-arrival",()=>{
            var expired=lot with{ExpiryDate=day.AddDays(-1)};var p=Plan(source:[origin with{Lot=expired}],lots:[expired],rule:policy with{ExpiryDayInclusive=false});
            Assert(p.Allocations.Single().Origin.Lot.ExpiryDate==day.AddDays(-1)&&p.DestinationDeltas.Single().Quantity==9);
        });
        Check("destination-warehouse-policy-and-local-day-are-explicit",()=>{
            Reject("POLICY",()=>Plan(rule:policy with{WarehouseId=1}));Reject("POLICY",()=>Plan(rule:policy with{PolicyApproved=false}));
            Reject("POLICY",()=>Plan(rule:policy with{WindowsTimeZoneId="Missing destination zone 999"}));
            Assert(Plan(rule:policy with{WindowsTimeZoneId="Pacific Standard Time"}).WarehouseDate==day.AddDays(-1));
        });
        Check("old-native-receipts-without-lot-settlements-must-be-reconciled",()=>
            Reject("LEGACY_PROVENANCE",()=>Plan(progress:[new(100,1,0,9)])));
        Check("settled-quantity-cannot-exceed-its-own-dispatch",()=>
            Reject("OVER_SETTLED",()=>Plan(history:[prior with{Quantity=11}])));
        Check("prior-settlement-needs-valid-actor-source-date-and-loss-audit",()=>{
            foreach(var h in new[]{prior with{PostingId=50},prior with{TransferReceiptId=0},prior with{ShipmentItemId=99},prior with{ProductId=6},prior with{LotId=2},
                prior with{EmployeeId=0},prior with{Quantity=.001m},prior with{RecordedAtUtc=now.AddTicks(1)},prior with{RecordedAtUtc=shipment.ShippedAtUtc.AddTicks(-1)},
                prior with{LostQuantity=1},prior with{LostQuantity=1,LossConfirmedByEmployeeId=9,Note=null}})
                Reject("SETTLEMENT_AUDIT",()=>Plan(history:[h]));
        });
        Check("duplicate-settlement-and-receipt-posting-rebinding-are-rejected",()=>{
            Reject("SETTLEMENT_AUDIT",()=>Plan(history:[prior,prior]));
            Reject("SETTLEMENT_AUDIT",()=>Plan(history:[prior,prior with{PostingId=61,Quantity=.01m}]));
            Reject("SETTLEMENT_AUDIT",()=>Plan(source:two,history:[prior with{Quantity=1},prior with{ShipmentItemId=1001,LotId=2,Quantity=1,EmployeeId=10}]));
        });
        Check("per-lot-pending-cannot-borrow-another-lots-remaining-quantity",()=>{
            var usedA=prior with{Quantity=6};
            Reject("OVER_PENDING",()=>Plan([new(100,4,0)],[new(1000,4,0)],source:two,history:[usedA],progress:[new(100,6,0,4)]));
            var p=Plan([new(100,4,0)],[new(1001,4,0)],source:two,history:[usedA],progress:[new(100,6,0,4)],note:null);
            Assert(p.IsComplete&&p.LotProgress.All(x=>x.Pending==0)&&p.DestinationDeltas.Single().LotId==2);
        });
        Check("native-progress-must-cover-every-line-without-negative-or-duplicate-values",()=>{
            Reject("NATIVE_PROGRESS",()=>Plan(progress:[]));Reject("NATIVE_PROGRESS",()=>Plan(progress:[waiting[0],waiting[0]]));
            foreach(var p in new[]{new TransferLotNativeProgress(101,0,0,10),new(100,0,0,9),new(100,-1,0,11)})Reject("NATIVE_PROGRESS",()=>Plan(progress:[p]));
        });
        Check("native-receipt-input-is-positive-bounded-and-not-duplicated",()=>{
            Reject("QUANTITY",()=>Plan(native:[]));
            Reject("NATIVE_INPUT",()=>Plan(native:[new(100,1,0),new(100,1,0)]));
            foreach(var n in new[]{new TransferLotNativeReceiveInput(101,9,0),new(100,11,0),new(100,0,0),new(100,-1,0),new(100,.001m,0)})
                Reject("NATIVE_INPUT",()=>Plan(native:[n]));
            Reject("QUANTITY",()=>Plan(input:Enumerable.Range(1,501).Select(x=>new TransferLotReceiveInput(x,1,0)).ToArray()));
        });
        Check("lot-input-cannot-forge-origin-duplicate-or-change-precision",()=>{
            Reject("LOT_INPUT",()=>Plan(input:[new(1000,4,0),new(1000,5,0)]));
            foreach(var i in new[]{new TransferLotReceiveInput(999,9,0),new(1000,0,0),new(1000,-1,0),new(1000,.001m,0)})Reject("LOT_INPUT",()=>Plan(input:[i]));
        });
        Check("received-and-lost-lot-totals-must-match-native-columns-separately",()=>{
            Reject("TOTAL",()=>Plan(input:[new(1000,8,0)]));
            Reject("TOTAL",()=>Plan([new(100,8,1)],[new(1000,9,0)],authority:manager));
        });
        Check("positive-receipt-requires-active-SKU-warehouse-and-ordinary-destination",()=>{
            Reject("LOCATION",()=>Plan(places:[locations[0],locations[1],locations[2] with{IsQuarantine=true},locations[3]]));
            Reject("LOCATION",()=>Plan(places:[locations[0],locations[1],locations[2] with{IsActive=false},locations[3]]));
            Reject("LOCATION",()=>Plan(rows:[line with{ProductActive=false}]));Reject("LOCATION",()=>Plan(doc:document with{ToWarehouseActive=false}));
        });
        Check("loss-only-resolution-does-not-invent-a-receipt-into-an-inactive-location",()=>{
            var p=Plan([new(100,0,10)],[new(1000,0,10)],authority:manager,doc:document with{ToWarehouseActive=false},rows:[line with{ProductActive=false}],
                places:[locations[0],locations[1],locations[2] with{IsActive=false,IsQuarantine=true},locations[3]],note:"All ten lost; manager confirmed");
            Assert(p.IsComplete&&p.DestinationDeltas.Count==0&&p.LotProgress.Single().Lost==10);
        });
        Check("source-warehouse-inactivity-does-not-discard-already-shipped-goods",()=>Assert(Plan(doc:document with{FromWarehouseActive=false}).DestinationDeltas.Single().Quantity==9));
        Check("destination-snapshot-needs-exact-lot-metadata-unique-keys-and-versions",()=>{
            Reject("BALANCE_SNAPSHOT",()=>Plan(destination:[existing,existing]));
            foreach(var b in new[]{existing with{BalanceVersion="bad"},existing with{Quantity=-1},existing with{LocationId=10},existing with{Lot=lot with{LotCode="OTHER"}}})
                Reject("BALANCE_SNAPSHOT",()=>Plan(destination:[b]));
        });
        Check("destination-lot-cannot-overflow-native-decimal18",()=>
            Reject("DESTINATION_CAPACITY",()=>Plan([new(100,.01m,0)],[new(1000,.01m,0)],destination:[existing with{Quantity=max}])));
        Check("destination-cell-capacity-includes-other-lots",()=>{
            var b=existing with{Lot=lotB,Quantity=max};
            Reject("DESTINATION_CAPACITY",()=>Plan([new(100,.01m,0)],[new(1000,.01m,0)],lots:[lot,lotB],destination:[b]));
            Assert(Plan([new(100,.01m,0)],[new(1000,.01m,0)],lots:[lot,lotB],destination:[b with{LocationId=21}]).DestinationDeltas.Single().Quantity==.01m);
        });
        Check("different-source-lines-merge-only-the-same-destination-lot-key",()=>{
            TransferLotLine[] rows=[line with{Quantity=6},line with{TransferDetailId=101,Quantity=4}];
            TransferLotOrigin[] source=[origin with{Quantity=6},origin with{ShipmentItemId=1001,TransferDetailId=101,Quantity=4}];
            var p=Plan([new(100,2,0),new(101,3,0)],[new(1000,2,0),new(1001,3,0)],rows:rows,source:source,progress:[new(100,0,0,6),new(101,0,0,4)]);
            Assert(p.DestinationDeltas.Single().Quantity==5&&p.Allocations.Count==2&&p.LotProgress.Sum(x=>x.Pending)==5);
        });
        Check("fractional-receipt-loss-and-pending-retain-two-decimal-places",()=>{
            var p=Plan([new(100,.03m,.01m)],[new(1000,.03m,.01m)],authority:manager);
            Assert(p.DestinationDeltas.Single().Quantity==.03m&&p.LotProgress.Single().Lost==.01m&&p.LotProgress.Single().Pending==9.96m);
        });
        Check("maximum-native-row-can-be-fully-received-without-rounding",()=>{
            var p=Plan([new(100,max,0)],[new(1000,max,0)],rows:[line with{Quantity=max}],source:[origin with{Quantity=max}],progress:[new(100,0,0,max)],note:null);
            Assert(p.IsComplete&&p.DestinationDeltas.Single().Quantity==max&&p.NativeProgress.Single().Received==max);
        });
        Check("distinct-prior-receipts-accumulate-without-resetting-transit",()=>{
            var p=Plan([new(100,1,0)],[new(1000,1,0)],history:[prior with{Quantity=4,RecordedAtUtc=now.AddHours(-2)},prior with{PostingId=61,TransferReceiptId=201,Quantity=5}],progress:afterNine,note:null);
            Assert(p.IsComplete&&p.LotProgress.Single().Received==10);
        });
        Check("omitted-prior-loss-cannot-be-hidden-by-equal-pending-totals",()=>
            Reject("LEGACY_PROVENANCE",()=>Plan([new(100,1,0)],[new(1000,1,0)],progress:[new(100,8,1,1)],history:[prior with{Quantity=9}])));
        Check("canonical-read-only-result-does-not-mutate-history-or-stock",()=>{
            var forward=Plan([new(100,5,0)],[new(1000,3,0),new(1001,2,0)],source:two);
            var reverse=Plan([new(100,5,0)],[new(1001,2,0),new(1000,3,0)],source:two.Reverse().ToArray(),places:locations.Reverse().ToArray());
            Assert(forward.Allocations.SequenceEqual(reverse.Allocations)&&forward.DestinationDeltas.SequenceEqual(reverse.DestinationDeltas)&&forward.LotProgress.SequenceEqual(reverse.LotProgress)
                &&((IList<TransferLotReceiveAllocation>)forward.Allocations).IsReadOnly&&((IList<TransferLotDestinationDelta>)forward.DestinationDeltas).IsReadOnly
                &&((IList<TransferLotTransitProgress>)forward.LotProgress).IsReadOnly&&((IList<TransferLotNativeProgress>)forward.NativeProgress).IsReadOnly
                &&existing.Quantity==9&&origin.Quantity==10&&prior.Quantity==9);
        });
        Console.WriteLine($"Transfer receipt logic: {passed}/{passed}; replay/transactions/SQL/HTTP/UI and T06 acceptance remain unverified.");return 0;
    }
}
