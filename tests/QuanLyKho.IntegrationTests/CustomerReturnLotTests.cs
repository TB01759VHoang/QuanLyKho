using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class CustomerReturnLotTests
{
    public static int Run()
    {
        int passed=0;
        CustomerReturnLotSource source=new(1,10,20,30,40,50,10,"GOOD");
        CustomerReturnLotOrigin a=new(100,20,30,10,40,60,6,0),b=new(100,20,30,10,40,61,4,0);
        LotReceiptLocation[] locations=[new(50,10,false),new(51,10,true),new(52,11,true),new(53,10,true,false)];
        CustomerReturnLotInput[] input=[new(1,100,60,6),new(1,100,61,4)];
        IReadOnlyList<CustomerReturnLotAllocation> Plan(CustomerReturnLotSource[]? s=null,CustomerReturnLotOrigin[]? o=null,
            CustomerReturnLotInput[]? i=null,LotReceiptLocation[]? l=null,int warehouse=10)=>
            CustomerReturnLotPlanner.Plan(warehouse,s??[source],o??[a,b],i??input,l??locations);
        void Assert(bool ok){if(!ok)throw new Exception("Customer return lot contract failed.");}
        void Check(string name,Action action){action();Console.WriteLine($"PASS LOT-CUSTOMER-RETURN-{++passed:D2} {name}");}
        void Reject(string code,Action action)
        {
            try{action();}catch(CustomerReturnLotValidationException error)when(error.Code==code){return;}
            throw new Exception($"Expected customer return rejection {code}.");
        }
        Check("Multiple-original-lots-keep-posting-document-line-and-SKU",()=>
        {
            var rows=Plan();Assert(rows.Count==2&&rows.Sum(x=>x.Quantity)==10);
            Assert(rows.All(x=>x.SourcePostingId==100&&x.ExportId==20&&x.ExportDetailId==30&&x.ProductId==40&&x.WarehouseId==10));
            Assert(rows.Select(x=>x.LotId).SequenceEqual(new[]{60,61}));
        });
        Check("Partial-return-subtracts-previously-returned-quantity",()=>
            Assert(Plan([source with{Quantity=3}],[a with{ReturnedQuantity=3},b],[new(1,100,60,3)]).Single().Quantity==3));
        Check("Prior-usage-cannot-be-returned-again",()=>
            Reject("OVER_RETURN",()=>Plan([source with{Quantity=4}],[a with{ReturnedQuantity=3},b],[new(1,100,60,4)])));
        Check("Shared-origin-cap-combines-good-and-damaged-native-lines",()=>
            Reject("OVER_RETURN",()=>Plan([source with{Quantity=4},source with{ReturnDetailId=2,Quantity=3,LocationId=51,Condition="DAMAGED"}],
                i:[new(1,100,60,4),new(2,100,60,3)])));
        Check("Same-original-lot-can-be-split-by-condition-within-cap",()=>
        {
            var rows=Plan([source with{Quantity=4},source with{ReturnDetailId=2,Quantity=2,LocationId=51,Condition="DAMAGED"}],
                i:[new(1,100,60,4),new(2,100,60,2)]);
            Assert(rows.Count==2&&rows[0].Condition=="GOOD"&&rows[1].Condition=="DAMAGED"&&rows[1].LocationId==51);
        });
        Check("Fully-returned-origin-rejected",()=>
            Reject("OVER_RETURN",()=>Plan([source with{Quantity=1}],[a with{ReturnedQuantity=6},b],[new(1,100,60,1)])));
        Check("Unknown-or-substituted-lot-rejected",()=>Reject("ORIGIN",()=>Plan(i:[new(1,100,99,10)])));
        Check("Wrong-posting-cannot-substitute-same-lot",()=>Reject("ORIGIN",()=>Plan(i:[new(1,101,60,10)])));
        Check("Wrong-original-export-document-rejected",()=>Reject("ORIGIN",()=>Plan(o:[a with{ExportId=21},b])));
        Check("Wrong-original-export-line-rejected",()=>Reject("ORIGIN",()=>Plan(o:[a with{ExportDetailId=31},b])));
        Check("Wrong-origin-warehouse-or-SKU-rejected",()=>
        {
            Reject("ORIGIN",()=>Plan(o:[a with{WarehouseId=11},b]));
            Reject("ORIGIN",()=>Plan(o:[a with{ProductId=41},b]));
        });
        Check("Damaged-return-requires-local-active-quarantine",()=>
        {
            foreach(int location in new[]{50,52,53,999})
                Reject("DESTINATION",()=>Plan([source with{Condition="DAMAGED",LocationId=location}]));
            Assert(Plan([source with{Condition="DAMAGED",LocationId=51}]).All(x=>x.LocationId==51));
        });
        Check("Good-return-can-stay-in-quarantine-as-existing-rule-allows",()=>
            Assert(Plan([source with{LocationId=51}]).All(x=>x.Condition=="GOOD"&&x.LocationId==51)));
        Check("Invalid-condition-not-silently-normalized",()=>
        {
            foreach(string value in new[]{"BAD","good","GOOD ",""})Reject("SOURCE",()=>Plan([source with{Condition=value}]));
        });
        Check("Base-unit-decimals-preserved-without-rounding",()=>
        {
            Assert(Plan([source with{Quantity=.03m}],i:[new(1,100,60,.01m),new(1,100,61,.02m)]).Sum(x=>x.Quantity)==.03m);
            foreach(decimal value in new[]{0m,-.01m,.001m,10000000000000000m})
                Reject("QUANTITY",()=>Plan(i:[new(1,100,60,value)]));
        });
        Check("Invalid-native-quantity-and-identity-rejected",()=>
        {
            foreach(var row in new[]{source with{Quantity=0},source with{Quantity=-1},source with{Quantity=.001m},source with{WarehouseId=11},
                source with{ReturnDetailId=0},source with{ExportId=0},source with{ExportDetailId=0},source with{ProductId=0}})
                Reject("SOURCE",()=>Plan([row]));
        });
        Check("Malformed-prior-usage-and-duplicate-origin-snapshots-rejected",()=>
        {
            foreach(var row in new[]{a with{ReturnedQuantity=-1},a with{ReturnedQuantity=7},a with{ReturnedQuantity=.001m},
                a with{ExportedQuantity=0},a with{PostingId=0},a with{LotId=0}})
                Reject("SOURCE_SNAPSHOT",()=>Plan(o:[row,b]));
            Reject("SOURCE_SNAPSHOT",()=>Plan(o:[a,a,b]));
        });
        Check("Duplicate-native-lines-locations-and-allocation-rejected",()=>
        {
            Reject("SOURCE",()=>Plan([source,source]));
            Reject("DESTINATION",()=>Plan(l:[locations[0],locations[0]]));
            Reject("DUPLICATE",()=>Plan(i:[new(1,100,60,3),new(1,100,60,3),new(1,100,61,4)]));
        });
        Check("Unknown-return-detail-rejected",()=>Reject("SOURCE",()=>Plan(i:[new(2,100,60,6)])));
        Check("Each-native-line-must-match-without-cross-line-offset",()=>
        {
            Reject("TOTAL",()=>Plan(i:[new(1,100,60,6)]));
            Reject("TOTAL",()=>Plan([source with{Quantity=4},source with{ReturnDetailId=2,Quantity=6}],
                i:[new(1,100,60,5),new(2,100,61,4),new(2,100,60,1)]));
        });
        Check("Empty-and-oversized-requests-rejected",()=>
        {
            Reject("SCOPE",()=>Plan(s:[]));Reject("SCOPE",()=>Plan(i:[]));Reject("SCOPE",()=>Plan(warehouse:0));
            Reject("SCOPE",()=>Plan(s:Enumerable.Repeat(source,51).ToArray()));
            Reject("SCOPE",()=>Plan(i:Enumerable.Repeat(input[0],501).ToArray()));
        });
        Check("Maximum-decimal-amount-remains-exact",()=>
        {
            decimal max=9999999999999999.99m;
            Assert(Plan([source with{Quantity=max}],[a with{ExportedQuantity=max}],[new(1,100,60,max)]).Single().Quantity==max);
        });
        Check("Result-is-stable-read-only-and-detached-from-input-array",()=>
        {
            var reversed=input.Reverse().ToArray();var plan=Plan(i:reversed);
            Assert(plan.SequenceEqual(Plan()));reversed[0]=new(1,100,999,4);
            Assert(plan.SequenceEqual(Plan())&&((ICollection<CustomerReturnLotAllocation>)plan).IsReadOnly);
        });
        Check("Null-collections-and-null-rows-fail-closed",()=>
        {
            int nulls=0;
            try{CustomerReturnLotPlanner.Plan(10,null!,[a],input,locations);}catch(ArgumentNullException){nulls++;}
            try{CustomerReturnLotPlanner.Plan(10,[source],null!,input,locations);}catch(ArgumentNullException){nulls++;}
            try{CustomerReturnLotPlanner.Plan(10,[source],[a],null!,locations);}catch(ArgumentNullException){nulls++;}
            try{CustomerReturnLotPlanner.Plan(10,[source],[a],input,null!);}catch(ArgumentNullException){nulls++;}
            Assert(nulls==4);Reject("SOURCE",()=>Plan([null!]));Reject("SOURCE_SNAPSHOT",()=>Plan(o:[null!]));
            Reject("SOURCE",()=>Plan(i:[null!]));Reject("DESTINATION",()=>Plan(l:[null!]));
        });
        Console.WriteLine($"Customer return lot planner tests: {passed}/{passed}. No SQL persistence, posting, ACL or UI execution claims.");
        return 0;
    }
}
