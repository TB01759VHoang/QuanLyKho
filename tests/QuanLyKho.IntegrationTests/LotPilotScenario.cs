using System.Text.Json;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

// No database writes. Use the independent expected totals and the application FEFO planner.
internal static class LotPilotScenario
{
    private record Key(string Warehouse,string Location,string Sku,string Lot);
    public static void Run()
    {
        var path=Path.Combine(Directory.GetCurrentDirectory(),"tests","acceptance","lo24-synthetic","scenario.json");
        using var json=JsonDocument.Parse(File.ReadAllText(path));
        var root=json.RootElement;
        var stock=new Dictionary<Key,int>();
        var expiry=new Dictionary<string,DateOnly?>();
        var bins=new Dictionary<string,string>();
        var quarantine=new HashSet<string>();
        var transit=new Dictionary<(string From,string To,string Sku,string Lot),int>();
        string Str(JsonElement e,string k)=>e.GetProperty(k).GetString()!;
        int Qty(JsonElement e,string k)=>e.GetProperty(k).GetInt32();
        Key Read(JsonElement e)=>new(Str(e,"warehouse"),Str(e,"location"),Str(e,"sku"),Str(e,"lot"));
        void Require(bool ok,string label){if(!ok)throw new Exception("Pilot mismatch "+label);}
        Require(Str(root,"classification")=="SYNTHETIC_QA_ONLY"&&!root.GetProperty("loadIntoProduction").GetBoolean(),"scope");
        foreach(var w in root.GetProperty("warehouses").EnumerateArray())
        foreach(var l in w.GetProperty("locations").EnumerateArray())
        {
            if(l.GetProperty("quarantine").GetBoolean())quarantine.Add(Str(l,"code"));
            else bins.Add(Str(w,"code"),Str(l,"code"));
        }
        foreach(var row in root.GetProperty("openingLots").EnumerateArray())
        {
            var key=Read(row);stock.Add(key,Qty(row,"quantity"));
            expiry[key.Lot]=DateOnly.TryParse(Str(row,"expires"),out var day)?day:null;
        }
        foreach(var day in root.GetProperty("days").EnumerateArray())
        {
            DateOnly date=DateOnly.Parse(Str(day,"date"));
            foreach(var doc in day.GetProperty("transactions").EnumerateArray())
            {
                string wh=Str(doc,doc.TryGetProperty("warehouse",out _)?"warehouse":"fromWarehouse");
                string sku=Str(doc,"sku");
                string lot=doc.TryGetProperty("lot",out var value)?value.GetString()!:"";
                var key=new Key(wh,bins[wh],sku,lot);
                switch(Str(doc,"type"))
                {
                    case "receipt":case "quality_receipt":
                        expiry[lot]=DateOnly.Parse(Str(doc,"expiry"));
                        stock.Add(key,Qty(doc,"good"));
                        if(Qty(doc,"quarantine")>0)stock.Add(key with {Location=Str(doc,"quarantineLocation")},Qty(doc,"quarantine"));
                        break;
                    case "expiry_review":
                        Require(expiry[lot]>=date&&expiry[lot]<=date.AddDays(7),"expiry");break;
                    case "quarantine_review":
                        Require(stock.Single(x=>x.Key.Lot==lot&&quarantine.Contains(x.Key.Location)).Value==2,"quarantine");break;
                    case "fefo_pick":
                        var rows=stock.Where(x=>x.Key.Warehouse==wh&&x.Key.Sku==sku).ToArray();
                        var plan=LotAllocator.Plan(rows.Select((x,i)=>new LotCandidate(i+1,1,1,1,x.Value,expiry[x.Key.Lot],
                            DateTimeOffset.UnixEpoch,IsQuarantine:quarantine.Contains(x.Key.Location))),1,1,Qty(doc,"quantity"),date,true);
                        var allocations=doc.GetProperty("allocations");
                        Require(plan.Picks.Count==allocations.GetArrayLength(),"picks");
                        foreach(var pick in plan.Picks)
                        {
                            var source=rows[pick.LotId-1].Key;
                            Require(allocations.EnumerateArray().Any(a=>Str(a,"lot")==source.Lot&&Qty(a,"quantity")==pick.Quantity),"FEFO");
                            stock[source]-=(int)pick.Quantity;
                        }
                        break;
                    case "transfer_partial_receive":
                        var destination=Str(doc,"toWarehouse");
                        var target=key with {Warehouse=destination,Location=bins[destination]};
                        stock[key]-=Qty(doc,"shipped");stock[target]=stock.GetValueOrDefault(target)+Qty(doc,"received");
                        transit.Add((wh,destination,sku,lot),Qty(doc,"shipped")-Qty(doc,"received"));break;
                    case "two_person_count":
                        Require(Str(doc,"counter1")!=Str(doc,"counter2")&&stock[key]==Qty(doc,"expectedQuantity")
                            &&Qty(doc,"countedQuantity")-stock[key]==Qty(doc,"variance"),"count");
                        // This branch models the expected result after a simulated approval only.
                        stock[key]=Qty(doc,"countedQuantity");break;
                    default: throw new Exception("Unhandled operation");
                }
            }
            var expected=day.GetProperty("expectedReconciliation");
            int isolated=stock.Where(x=>quarantine.Contains(x.Key.Location)).Sum(x=>x.Value);
            Require(stock.Values.All(q=>q>=0)&&stock.Values.Sum()-isolated==Qty(expected,"goodOnHand")
                &&isolated==Qty(expected,"quarantine")&&transit.Values.Sum()==Qty(expected,"inTransit"),"end of day");
            Console.WriteLine($"PASS LO24 simulation {date:yyyy-MM-dd} good={stock.Values.Sum()-isolated} quarantine={isolated} transit={transit.Values.Sum()}");
        }
        var final=root.GetProperty("finalExpectedBalances");
        Require(final.GetArrayLength()==stock.Count&&final.EnumerateArray().All(e=>stock[Read(e)]==Qty(e,"quantity")),"lot/bin closing");
        var pending=root.GetProperty("finalTransit");
        Require(pending.GetArrayLength()==transit.Count&&pending.EnumerateArray().All(e=>
            transit[(Str(e,"fromWarehouse"),Str(e,"toWarehouse"),Str(e,"sku"),Str(e,"lot"))]==Qty(e,"quantity")),"transit");
        Console.WriteLine("PASS LO24 simulation balance by lot and location, no real pilot days claimed");
    }
}
