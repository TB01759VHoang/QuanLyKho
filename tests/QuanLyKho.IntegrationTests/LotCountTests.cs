using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class LotCountTests
{
    public static int Run()
    {
        int passed=0;
        var now=new DateTimeOffset(2026,11,29,0,30,0,TimeSpan.Zero);
        var session=new LotCountSession(10,20,1,now.AddHours(-1),true);
        var policy=new WarehouseLotPolicy(20,"SE Asia Standard Time",true,true,true,"SYNTHETIC COUNT TEST ONLY");
        var cell=new LotCountCell(1,20,50,40,10,session.CapturedAt.UtcDateTime.AddDays(-1));
        var a=new LotCountBalance(1,60,20,50,40,6,"ABCDEF0000000001",true,false,false,true,new(2026,12,31),now.AddDays(-3));
        var b=a with{LotId=61,Quantity=4,BalanceVersion="ABCDEF0000000002"};
        LotCountSnapshot Snapshot(LotCountBalance[]? rows=null,LotCountCell[]? cells=null,LotCountSession? context=null)=>
            LotCountPlanner.Capture(context??session,cells??[cell],rows??[a,b]);
        LotCountFirst[] First(LotCountSnapshot s)=>s.Balances.Select(x=>new LotCountFirst(x.StockCheckDetailId,x.LotId,
            x.Quantity,2,s.Session.CapturedAt.AddMinutes(10))).Concat(s.Cells.Where(x=>!s.Balances.Any(b=>b.StockCheckDetailId==x.StockCheckDetailId))
                .Select(x=>new LotCountFirst(x.StockCheckDetailId,null,0,2,s.Session.CapturedAt.AddMinutes(10)))).ToArray();
        LotCountSecond[] Second(LotCountFirst[] rows)=>rows.Select(x=>new LotCountSecond(x.StockCheckDetailId,x.LotId,
            x.Quantity,3,x.RecordedAt.AddMinutes(10),x.Quantity,x.EmployeeId,x.RecordedAt)).ToArray();
        LotCountPlan Review(LotCountSnapshot? snap=null,LotCountCell[]? currentCells=null,LotCountBalance[]? currentRows=null,
            LotCountFirst[]? first=null,LotCountSecond[]? second=null,int reviewer=4,WarehouseLotPolicy? p=null,DateTimeOffset? instant=null,
            Dictionary<int,bool>? expiry=null,Dictionary<int,decimal>? holds=null)
        {
            var s=snap??Snapshot();var one=first??First(s);
            return LotCountPlanner.Review(s,currentCells??s.Cells.ToArray(),currentRows??s.Balances.ToArray(),one,second??Second(one),
                reviewer,p??policy,instant??now,expiry??new(){{40,true}},holds??new(){{40,0}});
        }
        void Assert(bool value){if(!value)throw new Exception("Lot count contract failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-COUNT-{++passed:D2} {name}");}
        void Reject(string code,Action action)
        {
            try{action();}catch(LotCountValidationException error)when(error.Code==code){return;}
            throw new Exception($"Expected lot count rejection {code}.");
        }
        void RejectType<T>(Action action)where T:Exception
        {
            try{action();}catch(T){return;}throw new Exception($"Expected {typeof(T).Name}.");
        }
        var snapshot=Snapshot();var first=First(snapshot);var second=Second(first);
        Check("Unchanged-count-still-requires-two-rounds-and-independent-review",()=>
        {
            var plan=Review();Assert(!plan.RequiresPosting&&plan.Deltas.Count==0&&plan.Cells.Single().QuantityChange==0);
            Assert(plan.StockCheckId==10&&plan.WarehouseId==20&&plan.ReviewedByEmployeeId==4&&plan.WarehouseDate==new DateOnly(2026,11,29));
        });
        Check("T07-two-counts-retained-with-second-count-authoritative",()=>
        {
            var one=new[]{first[0] with{Quantity=5},first[1]};var two=Second(one);two[0]=two[0] with{Quantity=4};
            var plan=Review(first:one,second:two);var c=plan.Cells.Single();
            Assert(c.SystemQuantity==10&&c.FirstQuantity==9&&c.SecondQuantity==8&&c.QuantityChange==-2);
            var delta=plan.Deltas.Single();Assert(plan.RequiresPosting&&delta.LotId==60&&delta.Before==6&&delta.After==4
                &&delta.ExpectedBalanceVersion==a.BalanceVersion&&delta.WarehouseId==20&&delta.LocationId==50&&delta.ProductId==40);
        });
        Check("Net-zero-native-adjustment-still-requires-lot-posting",()=>
        {
            var two=new[]{second[0] with{Quantity=5},second[1] with{Quantity=5}};var plan=Review(second:two);
            Assert(plan.RequiresPosting&&plan.Cells.Single().QuantityChange==0&&plan.Deltas.Count==2&&plan.Deltas.Sum(x=>x.QuantityChange)==0);
        });
        Check("Zero-final-quantity-is-a-real-negative-lot-delta",()=>
        {
            var plan=Review(second:[second[0] with{Quantity=0},second[1]]);
            Assert(plan.Deltas.Single().QuantityChange==-6&&plan.Cells.Single().SecondQuantity==4);
        });
        Check("Positive-count-delta-keeps-existing-lot-and-rowversion",()=>
        {
            var d=Review(second:[second[0] with{Quantity=7},second[1]]).Deltas.Single();
            Assert(d.LotId==60&&d.QuantityChange==1&&d.ExpectedBalanceVersion==a.BalanceVersion);
        });
        Check("T07-missing-lot-in-first-round-is-not-treated-as-zero",()=>Reject("FIRST_COUNT",()=>Review(first:[first[0]])));
        Check("Missing-second-round-even-with-no-variance-is-blocked",()=>Reject("SECOND_COUNT",()=>Review(second:[])));
        Check("Duplicate-first-observation-rejected",()=>Reject("FIRST_COUNT",()=>Review(first:[first[0],first[0]])));
        Check("Duplicate-second-observation-rejected",()=>Reject("SECOND_COUNT",()=>Review(second:[second[0],second[0]])));
        Check("Unknown-observation-cannot-create-a-new-lot",()=>
        {
            Reject("FIRST_COUNT",()=>Review(first:[first[0] with{LotId=999},first[1]]));
            Reject("SECOND_COUNT",()=>Review(second:[second[0] with{LotId=999},second[1]]));
        });
        Check("Observation-cannot-borrow-another-cell",()=>
        {
            Reject("FIRST_COUNT",()=>Review(first:[first[0] with{StockCheckDetailId=2},first[1]]));
            Reject("SECOND_COUNT",()=>Review(second:[second[0] with{StockCheckDetailId=2},second[1]]));
        });
        Check("Negative-fractional-and-out-of-range-observations-rejected",()=>
        {
            foreach(decimal q in new[]{-1m,.001m,10000000000000000m})
            {
                Reject("FIRST_COUNT",()=>Review(first:[first[0] with{Quantity=q},first[1]]));
                Reject("SECOND_COUNT",()=>Review(second:[second[0] with{Quantity=q},second[1]]));
            }
        });
        Check("Native-cell-total-overflow-blocked-in-either-round",()=>
        {
            Reject("CELL_PRECISION",()=>Review(first:[first[0] with{Quantity=9999999999999999.99m},first[1]]));
            Reject("CELL_PRECISION",()=>Review(second:[second[0] with{Quantity=9999999999999999.99m},second[1]]));
        });
        Check("Invalid-and-null-counter-rows-rejected",()=>
        {
            Reject("FIRST_COUNT",()=>Review(first:[null!,first[1]],second:second));
            Reject("SECOND_COUNT",()=>Review(second:[null!,second[1]]));
            Reject("FIRST_COUNT",()=>Review(first:[first[0] with{EmployeeId=0},first[1]]));
            Reject("SECOND_COUNT",()=>Review(second:[second[0] with{EmployeeId=-1},second[1]]));
        });
        Check("Same-person-cannot-perform-both-rounds",()=>Reject("SAME_COUNTER",()=>Review(second:
            second.Select(x=>x with{EmployeeId=2}).ToArray())));
        Check("First-counter-must-be-consistent-with-native-cell-audit",()=>Reject("CELL_COUNTER",()=>Review(first:
            [first[0],first[1] with{EmployeeId=5}])));
        Check("Second-counter-must-be-consistent-with-native-cell-audit",()=>Reject("CELL_COUNTER",()=>Review(second:
            [second[0],second[1] with{EmployeeId=5}])));
        Check("Creator-cannot-approve-even-an-unchanged-count",()=>Reject("INDEPENDENT_REVIEW",()=>Review(reviewer:1)));
        Check("Either-counter-cannot-approve-even-an-unchanged-count",()=>
        {
            Reject("INDEPENDENT_REVIEW",()=>Review(reviewer:2));Reject("INDEPENDENT_REVIEW",()=>Review(reviewer:3));
        });
        Check("First-count-before-snapshot-or-in-future-rejected",()=>
        {
            Reject("FIRST_COUNT",()=>Review(first:[first[0] with{RecordedAt=session.CapturedAt.AddTicks(-1)},first[1]]));
            Reject("FIRST_COUNT",()=>Review(first:[first[0] with{RecordedAt=now.AddTicks(1)},first[1]]));
        });
        Check("Second-count-before-first-or-in-future-rejected",()=>
        {
            Reject("FIRST_CHANGED",()=>Review(second:[second[0] with{RecordedAt=first[0].RecordedAt.AddTicks(-1)},second[1]]));
            Reject("SECOND_COUNT",()=>Review(second:[second[0] with{RecordedAt=now.AddTicks(1)},second[1]]));
        });
        Check("Second-count-binds-first-quantity-employee-and-timestamp",()=>
        {
            foreach(var changed in new[]{second[0] with{FirstQuantity=5},second[0] with{FirstEmployeeId=5},
                second[0] with{FirstRecordedAt=first[0].RecordedAt.AddTicks(1)}})
                Reject("FIRST_CHANGED",()=>Review(second:[changed,second[1]]));
        });
        Check("T07-first-round-edit-after-recount-is-detected",()=>Reject("FIRST_CHANGED",()=>Review(
            first:[first[0] with{Quantity=5},first[1]],second:second)));
        Check("T07-stock-updated-with-same-quantity-is-stale",()=>Reject("STALE",()=>Review(currentCells:
            [cell with{StockVersion=cell.StockVersion.AddTicks(1)}])));
        Check("Lot-rowversion-update-with-same-quantity-is-stale",()=>Reject("STALE",()=>Review(currentRows:
            [a with{BalanceVersion="ABCDEF0000000011"},b])));
        Check("Changed-lot-distribution-with-same-native-total-is-stale",()=>Reject("STALE",()=>Review(currentRows:
            [a with{Quantity=5},b with{Quantity=5}])));
        Check("Substituted-lot-with-same-total-is-stale",()=>Reject("STALE",()=>Review(currentRows:[a,b with{LotId=62}])));
        Check("New-zero-lot-row-is-part-of-snapshot-identity",()=>Reject("STALE",()=>Review(currentRows:
            [a,b,b with{LotId=62,Quantity=0}])));
        Check("Removed-zero-lot-row-is-stale",()=>Reject("STALE",()=>Review(snap:Snapshot([a,b,b with{LotId=62,Quantity=0}]),currentRows:[a,b])));
        Check("New-warehouse-cell-even-if-empty-is-stale",()=>Reject("STALE",()=>Review(currentCells:
            [cell,cell with{StockCheckDetailId=2,LocationId=51,SystemQuantity=0}])));
        Check("Missing-current-cells-and-orphaned-balances-block-review",()=>
        {
            Reject("STOCK_CONTEXT",()=>Review(currentCells:[]));Reject("LOT_CONTEXT",()=>Review(currentRows:[a,b with{StockCheckDetailId=2}]));
        });
        Check("Metadata-and-eligibility-changes-are-stale",()=>
        {
            foreach(var row in new[]{a with{IsVerified=false},a with{IsQuarantine=true},a with{IsActive=false},
                a with{ExpiryDate=new(2026,12,30)},a with{ReceivedAt=null},a with{IsOpeningCohort=true}})
                Reject("STALE",()=>Review(currentRows:[row,b]));
        });
        Check("Stock-lot-reconciliation-required-at-capture-and-review",()=>
        {
            Reject("RECONCILIATION",()=>Snapshot([a with{Quantity=5},b]));
            Reject("RECONCILIATION",()=>Review(currentRows:[a with{Quantity=5},b]));
        });
        Check("Session-requires-recount-policy-and-valid-identity",()=>
        {
            foreach(var context in new[]{session with{StockCheckId=0},session with{WarehouseId=0},session with{CreatedByEmployeeId=0},
                session with{CapturedAt=DateTimeOffset.MinValue},session with{EnforceRecount=false}})
                Reject("SESSION",()=>Snapshot(context:context));
        });
        Check("Invalid-or-duplicate-native-cells-rejected",()=>
        {
            foreach(var row in new[]{cell with{StockCheckDetailId=0},cell with{WarehouseId=21},cell with{LocationId=0},cell with{ProductId=0},
                cell with{SystemQuantity=-1},cell with{SystemQuantity=.001m},cell with{StockVersion=default}})
                Reject("STOCK_CONTEXT",()=>Snapshot(cells:[row]));
            Reject("STOCK_CONTEXT",()=>Snapshot(cells:[cell,cell]));
            Reject("STOCK_CONTEXT",()=>Snapshot(cells:[cell,cell with{StockCheckDetailId=2}]));
            Reject("STOCK_CONTEXT",()=>Snapshot(cells:[null!]));
        });
        Check("Invalid-duplicate-or-cross-scope-lot-balances-rejected",()=>
        {
            foreach(var row in new[]{a with{LotId=0},a with{WarehouseId=21},a with{LocationId=51},a with{ProductId=41},
                a with{Quantity=-1},a with{Quantity=.001m},a with{BalanceVersion=""},a with{BalanceVersion=new('G',16)},a with{IsUnknown=true}})
                Reject("LOT_CONTEXT",()=>Snapshot([row,b]));
            Reject("LOT_CONTEXT",()=>Snapshot([a,a]));Reject("LOT_CONTEXT",()=>Snapshot([null!,b]));
        });
        Check("Same-lot-metadata-across-cells-must-agree",()=>
        {
            var c=cell with{StockCheckDetailId=2,LocationId=51,SystemQuantity=1};
            foreach(var row in new[]{a with{StockCheckDetailId=2,LocationId=51,Quantity=1,ExpiryDate=new(2026,12,30)},
                a with{StockCheckDetailId=2,LocationId=51,Quantity=1,ReceivedAt=null}})
                Reject("LOT_CONTEXT",()=>Snapshot([a,b,row],[cell,c]));
        });
        Check("Same-lot-may-span-ordinary-and-quarantine-cells",()=>
        {
            var c=cell with{StockCheckDetailId=2,LocationId=51,SystemQuantity=1};
            var s=Snapshot([a,b,a with{StockCheckDetailId=2,LocationId=51,Quantity=1,IsQuarantine=true}],[cell,c]);
            Assert(Review(snap:s).HoldImpacts.Single().EligibleBefore==10);
        });
        Check("Net-zero-shift-into-expired-stock-cannot-consume-holds",()=>
        {
            var s=Snapshot([a,b with{ExpiryDate=new(2026,11,28)}]);
            Reject("HELD_SHORTAGE",()=>Review(snap:s,second:[second[0] with{Quantity=5},second[1] with{Quantity=5}],holds:new(){{40,6}}));
        });
        Check("Net-zero-shift-into-unknown-stock-cannot-consume-holds",()=>
        {
            var unknown=b with{IsUnknown=true,IsVerified=false,ReceivedAt=null,ExpiryDate=null};var s=Snapshot([a,unknown]);
            var two=new[]{second[0] with{Quantity=5},second[1] with{Quantity=5}};
            Reject("HELD_SHORTAGE",()=>Review(snap:s,second:two,holds:new(){{40,6}}));
            var plan=Review(snap:s,second:two);Assert(plan.RequiresPosting&&plan.HoldImpacts.Single().EligibleAfterSecond==5);
            Assert(s.Balances.Single(x=>x.LotId==61)==unknown);
        });
        Check("Unknown-stock-cannot-be-promoted-through-current-snapshot",()=>
        {
            var unknown=b with{IsUnknown=true,IsVerified=false,ReceivedAt=null,ExpiryDate=null};
            Reject("STALE",()=>Review(snap:Snapshot([a,unknown]),currentRows:[a,b]));
        });
        Check("Quarantine-and-inactive-stock-are-counted-but-not-eligible",()=>
        {
            foreach(var row in new[]{b with{IsQuarantine=true},b with{IsActive=false}})
            {
                var plan=Review(snap:Snapshot([a,row]));Assert(plan.Cells.Single().SecondQuantity==10&&plan.HoldImpacts.Single().EligibleAfterSecond==6);
            }
        });
        Check("Unknown-warehouse-age-is-not-replaced-with-a-fake-date",()=>
        {
            var s=Snapshot([a,b with{ReceivedAt=null}]);Assert(s.Balances[1].ReceivedAt is null);
            Assert(Review(snap:s).HoldImpacts.Single().EligibleBefore==6);
        });
        Check("Future-warehouse-age-cannot-inflate-eligible-stock",()=>
            Assert(Review(snap:Snapshot([a,b with{ReceivedAt=now.AddDays(1)}])).HoldImpacts.Single().EligibleBefore==6));
        Check("Opening-cohort-requires-current-warehouse-policy",()=>
        {
            var s=Snapshot([a,b with{IsOpeningCohort=true}]);
            Assert(Review(snap:s,p:policy with{OpeningCohortFifoAllowed=false}).HoldImpacts.Single().EligibleBefore==6);
            Assert(Review(snap:s).HoldImpacts.Single().EligibleBefore==10);
        });
        Check("Expiry-local-day-boundary-is-rechecked-at-review",()=>
        {
            var s=Snapshot([a,b with{ExpiryDate=new(2026,11,29)}]);
            Assert(Review(snap:s).HoldImpacts.Single().EligibleBefore==10);
            Assert(Review(snap:s,instant:now.AddHours(18)).HoldImpacts.Single().EligibleBefore==6);
            Reject("HELD_SHORTAGE",()=>Review(snap:s,instant:now.AddHours(18),holds:new(){{40,10}}));
        });
        Check("Expiry-day-inclusive-policy-is-explicit",()=>
            Assert(Review(snap:Snapshot([a,b with{ExpiryDate=new(2026,11,29)}]),p:policy with{ExpiryDayInclusive=false})
                .HoldImpacts.Single().EligibleBefore==6));
        Check("Missing-expiry-allowed-only-for-a-SKU-that-does-not-require-it",()=>
        {
            var s=Snapshot([a,b with{ExpiryDate=null}]);Assert(Review(snap:s).HoldImpacts.Single().EligibleBefore==6);
            Assert(Review(snap:s,expiry:new(){{40,false}}).HoldImpacts.Single().EligibleBefore==10);
        });
        Check("First-shortage-can-be-resolved-by-independent-second-count",()=>
        {
            var one=new[]{first[0] with{Quantity=5},first[1]};var two=Second(one);two[0]=two[0] with{Quantity=6};
            var plan=Review(first:one,second:two,holds:new(){{40,10}});var impact=plan.HoldImpacts.Single();
            Assert(!plan.RequiresPosting&&impact.FirstCountHasShortage&&impact.EligibleAfterFirst==9&&impact.EligibleAfterSecond==10);
        });
        Check("Final-shortage-rejected-without-releasing-sales-holds",()=>Reject("HELD_SHORTAGE",()=>Review(
            second:[second[0] with{Quantity=5},second[1]],holds:new(){{40,10}})));
        Check("All-held-stock-protected-including-an-existing-deficit",()=>Reject("HELD_SHORTAGE",()=>Review(holds:new(){{40,11}})));
        Check("Missing-or-malformed-server-hold-context-rejected",()=>
        {
            Reject("HOLD_CONTEXT",()=>Review(expiry:[]));Reject("HOLD_CONTEXT",()=>Review(holds:[]));
            foreach(decimal q in new[]{-1m,.001m,100000000000000000000000000m})
                Reject("HOLD_CONTEXT",()=>Review(holds:new(){{40,q}}));
        });
        Check("Different-products-cannot-subsidize-each-others-holds",()=>
        {
            var c=cell with{StockCheckDetailId=2,LocationId=52,ProductId=41,SystemQuantity=2};
            var row=a with{StockCheckDetailId=2,LotId=70,LocationId=52,ProductId=41,Quantity=2};var s=Snapshot([a,b,row],[cell,c]);
            var expiry=new Dictionary<int,bool>{{40,true},{41,true}};
            Reject("HELD_SHORTAGE",()=>Review(snap:s,expiry:expiry,holds:new(){{40,0},{41,3}}));
            Assert(Review(snap:s,expiry:expiry,holds:new(){{40,10},{41,2}}).HoldImpacts.Count==2);
        });
        Check("Fractional-base-units-retain-both-decimal-places",()=>
        {
            var s=Snapshot([a with{Quantity=.03m},b with{Quantity=.07m}],[cell with{SystemQuantity=.10m}]);
            var two=Second(First(s));two[0]=two[0] with{Quantity=.02m};two[1]=two[1] with{Quantity=.08m};var plan=Review(snap:s,second:two);
            Assert(plan.RequiresPosting&&plan.Deltas[0].QuantityChange==-.01m&&plan.Deltas[1].QuantityChange==.01m
                &&plan.Cells.Single().QuantityChange==0&&plan.HoldImpacts.Single().EligibleAfterSecond==.10m);
        });
        Check("Warehouse-product-aggregate-may-exceed-one-lot-precision",()=>
        {
            const decimal max=9999999999999999.99m;
            var c=cell with{StockCheckDetailId=2,LocationId=51,SystemQuantity=max};
            var s=Snapshot([a with{Quantity=max},a with{StockCheckDetailId=2,LotId=62,LocationId=51,Quantity=max}],
                [cell with{SystemQuantity=max},c]);
            Assert(Review(snap:s,holds:new(){{40,max+max}}).HoldImpacts.Single().EligibleAfterSecond==19999999999999999.98m);
        });
        Check("Empty-native-cell-has-two-explicit-observations-without-inventing-a-lot",()=>
        {
            var s=Snapshot(cells:[cell,cell with{StockCheckDetailId=2,LocationId=51,SystemQuantity=0}]);
            var one=First(s);var two=Second(one);
            Assert(one.Single(x=>x.StockCheckDetailId==2).LotId is null&&two.Single(x=>x.StockCheckDetailId==2).LotId is null);
            Assert(Review(snap:s,first:one,second:two).Cells.Single(x=>x.StockCheckDetailId==2).SecondQuantity==0);
        });
        Check("Empty-cell-cannot-be-silently-treated-as-counted-in-either-round",()=>
        {
            var s=Snapshot(cells:[cell,cell with{StockCheckDetailId=2,LocationId=51,SystemQuantity=0}]);
            Reject("FIRST_COUNT",()=>Review(snap:s,first:first));Reject("SECOND_COUNT",()=>Review(snap:s,second:second));
        });
        Check("Positive-empty-cell-count-needs-provenance-reconciliation",()=>
        {
            var s=Snapshot(cells:[cell,cell with{StockCheckDetailId=2,LocationId=51,SystemQuantity=0}]);
            var one=First(s);var two=Second(one);one[2]=one[2] with{Quantity=1};two[2]=two[2] with{Quantity=1};
            Reject("FIRST_COUNT",()=>Review(snap:s,first:one,second:two));
            Reject("SECOND_COUNT",()=>Review(snap:s,second:two));
        });
        Check("Wholly-empty-inventory-still-needs-two-independent-counters",()=>
        {
            var s=Snapshot([], [cell with{SystemQuantity=0}]);var one=First(s);var two=Second(one);
            Assert(one.Length==1&&one[0].LotId is null&&!Review(snap:s).RequiresPosting);
            Reject("FIRST_COUNT",()=>Review(snap:s,first:[],second:two));
            Reject("SECOND_COUNT",()=>Review(snap:s,second:[]));
            Reject("SAME_COUNTER",()=>Review(snap:s,second:[two[0] with{EmployeeId=2}]));
            Reject("INDEPENDENT_REVIEW",()=>Review(snap:s,reviewer:2));
        });
        Check("Empty-observation-cannot-hide-a-real-lot-or-reuse-zero-as-an-identity",()=>
        {
            Reject("FIRST_COUNT",()=>Review(first:[first[0] with{LotId=null},first[1]],second:second));
            Reject("SECOND_COUNT",()=>Review(second:[second[0] with{LotId=0},second[1]]));
        });
        Check("Warehouse-total-zero-can-still-require-native-deltas-in-each-cell",()=>
        {
            var c=cell with{StockCheckDetailId=2,LocationId=51,SystemQuantity=2};
            var s=Snapshot([a,b,a with{StockCheckDetailId=2,LocationId=51,Quantity=2}],[cell,c]);
            var two=Second(First(s));two[0]=two[0] with{Quantity=5};two[2]=two[2] with{Quantity=3};var plan=Review(snap:s,second:two);
            Assert(plan.RequiresPosting&&plan.Cells.Sum(x=>x.QuantityChange)==0&&plan.Cells.Count(x=>x.QuantityChange!=0)==2);
        });
        Check("Reviewer-must-be-independent-of-counters-in-every-cell",()=>
        {
            var c=cell with{StockCheckDetailId=2,LocationId=51,SystemQuantity=2};
            var s=Snapshot([a,b,a with{StockCheckDetailId=2,LocationId=51,Quantity=2}],[cell,c]);
            var one=First(s);one[2]=one[2] with{EmployeeId=5};var two=Second(one);two[2]=two[2] with{EmployeeId=6};
            Reject("INDEPENDENT_REVIEW",()=>Review(snap:s,first:one,second:two,reviewer:5));
            Reject("INDEPENDENT_REVIEW",()=>Review(snap:s,first:one,second:two,reviewer:6));
            Assert(!Review(snap:s,first:one,second:two,reviewer:7).RequiresPosting);
        });
        Check("Existing-zero-lot-can-be-counted-positive-without-creating-identity",()=>
        {
            var s=Snapshot([a,b,b with{LotId=62,Quantity=0}]);var two=Second(First(s));two[2]=two[2] with{Quantity=.01m};
            var d=Review(snap:s,second:two).Deltas.Single();Assert(d.LotId==62&&d.Before==0&&d.After==.01m);
        });
        Check("Zero-balance-lots-still-require-both-observations",()=>
        {
            var s=Snapshot([a,b,b with{LotId=62,Quantity=0}]);
            Reject("FIRST_COUNT",()=>Review(snap:s,first:first));Reject("SECOND_COUNT",()=>Review(snap:s,second:second));
        });
        Check("Order-and-hex-case-do-not-cause-a-false-stale-result",()=>
        {
            Assert(!Review(currentRows:[b with{BalanceVersion=b.BalanceVersion.ToLowerInvariant()},a with{BalanceVersion=a.BalanceVersion.ToLowerInvariant()}],
                first:first.Reverse().ToArray(),second:second.Reverse().ToArray()).RequiresPosting);
        });
        Check("Capture-copies-input-arrays-and-results-are-read-only",()=>
        {
            var rows=new[]{a,b};var cells=new[]{cell};var s=Snapshot(rows,cells);rows[0]=a with{Quantity=1};cells[0]=cell with{SystemQuantity=1};
            Assert(s.Balances[0].Quantity==6&&s.Cells[0].SystemQuantity==10);
            RejectType<NotSupportedException>(()=>((IList<LotCountBalance>)s.Balances)[0]=a with{Quantity=1});
            var plan=Review();RejectType<NotSupportedException>(()=>((IList<LotCountCellResult>)plan.Cells).Clear());
        });
        Check("Review-requires-valid-actor-warehouse-time-and-approved-policy",()=>
        {
            Reject("REVIEW",()=>Review(reviewer:0));Reject("REVIEW",()=>Review(p:policy with{WarehouseId=21}));
            Reject("REVIEW",()=>Review(instant:session.CapturedAt.AddTicks(-1)));
            RejectType<ArgumentException>(()=>Review(p:policy with{PolicyApproved=false}));
            RejectType<TimeZoneNotFoundException>(()=>Review(p:policy with{WindowsTimeZoneId="NOT A TIMEZONE"}));
        });
        Check("Null-input-collections-fail-before-any-side-effects",()=>
        {
            RejectType<ArgumentNullException>(()=>LotCountPlanner.Capture(session,null!,[a,b]));
            RejectType<ArgumentNullException>(()=>LotCountPlanner.Capture(session,[cell],null!));
            RejectType<ArgumentNullException>(()=>LotCountPlanner.Review(snapshot,[cell],[a,b],null!,second,4,policy,now,new Dictionary<int,bool>{{40,true}},new Dictionary<int,decimal>{{40,0}}));
        });
        Check("Lot-code-or-manufacture-date-edit-without-balance-version-change-is-stale",()=>
        {
            var coded=a with{LotCode="LOT-A",ManufactureDate=new(2026,1,1)};var s=Snapshot([coded,b]);
            Reject("STALE",()=>Review(snap:s,currentRows:[coded with{LotCode="LOT-A-RENAMED"},b]));
            Reject("STALE",()=>Review(snap:s,currentRows:[coded with{ManufactureDate=new(2026,1,2)},b]));
        });
        Check("Conflicting-lot-code-dates-and-unknown-identity-are-rejected",()=>
        {
            Reject("LOT_CONTEXT",()=>Snapshot([a with{ManufactureDate=new(2027,1,1)},b]));
            Reject("LOT_CONTEXT",()=>Snapshot([a with{LotCode="__UNVERIFIED__"},b]));
            var c=cell with{StockCheckDetailId=2,LocationId=51,SystemQuantity=1};
            Reject("LOT_CONTEXT",()=>Snapshot([a with{LotCode="A"},b,a with{StockCheckDetailId=2,LocationId=51,Quantity=1,LotCode="B"}],[cell,c]));
        });
        Console.WriteLine($"Lot count planner tests: {passed}/{passed}. Pure domain review only; no SQL, controller, posting or concurrency execution claims.");
        return 0;
    }
}
