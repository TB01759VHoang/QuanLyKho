using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

/// <summary>Real source MVC boundary, recording fake workflow, test-only authentication and closed SQL metadata.</summary>
internal static class TransferLotSourceHttpTests
{
    private const string Base = "/Transfers/7/Lots/Source";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static async Task<int> RunAsync()
    {
        int passed = 0;
        void Assert(bool ok, string why = "Source HTTP assertion failed") { if (!ok) throw new Exception(why); }
        void Pass(string name) => Console.WriteLine($"PASS LOT-SOURCE-HTTP-{++passed:D3} {name}");
        HttpClient Client(WebApplicationFactory<global::Program> f, string? user = "manager")
        {
            var c = f.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
            if (user is not null) c.DefaultRequestHeaders.Add("X-Lot-Source-User", user);
            return c;
        }
        var fake = new RecordingWorkflow();
        await using var factory = Factory("true", "QuanLyKho_Integration_Lots_Source_Http", fake);
        using var client = Client(factory);
        async Task<JsonElement> Read(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();
        using (var anonymous = Client(factory, null))
        { using var r = await anonymous.GetAsync(Base); Assert(r.StatusCode == HttpStatusCode.Unauthorized && fake.Calls == 0); Pass("anonymous-cannot-read-source"); }
        foreach (string user in new[] { "reader", "receiver", "no-read", "no-employee", "bad-employee", "admin-no-employee" })
        {
            using var denied = Client(factory, user); using var r = await denied.GetAsync(Base);
            Assert(r.StatusCode == HttpStatusCode.Forbidden && fake.Calls == 0, "Source claims denial: " + user); Pass("claims-deny-" + user);
        }
        foreach (var (flag, catalog) in new (string?, string)[] {
            (null,"QuanLyKho_Integration_Lots_Source_Http"),("false","QuanLyKho_Integration_Lots_Source_Http"),("invalid","QuanLyKho_Integration_Lots_Source_Http"),
            ("true","QuanLyKho"),("true","QuanLyKho_Integration_Demo"),("true","QuanLyKho_Integration_Lots_"),
            ("true","xQuanLyKho_Integration_Lots_Source_Http"),("true","QuanLyKho_Integration_Lots_Source-Http"),("true","quanlykho_Integration_Lots_Source_Http") })
        {
            var f = new RecordingWorkflow(); await using var off = Factory(flag, catalog, f); using var c = Client(off);
            using var response = await c.GetAsync(Base); Assert(response.StatusCode == HttpStatusCode.NotFound && f.Calls == 0);
            using var scope = off.Services.CreateScope(); Assert(scope.ServiceProvider.GetRequiredService<WarehouseDbContext>().Database.GetDbConnection().State == ConnectionState.Closed);
            Pass("disabled-or-nonisolation-" + (flag ?? "missing") + "-" + catalog);
        }
        using (var r = await client.GetAsync("/Transfers/7/Lots/Receive"))
        { Assert(r.StatusCode == HttpStatusCode.NotFound && fake.Calls == 0); Pass("enabling-source-experiment-does-not-enable-receive"); }
        {
            var f = new RecordingWorkflow(); await using var off = Factory(null, "QuanLyKho_Integration_Lots_Source_Http", f, "true"); using var c = Client(off);
            using var response = await c.GetAsync(Base); Assert(response.StatusCode == HttpStatusCode.NotFound && f.Calls == 0); Pass("enabling-receive-experiment-does-not-enable-source");
        }
        string token;
        using (var r = await client.GetAsync(Base))
        {
            Assert(r.StatusCode == HttpStatusCode.OK, await r.Content.ReadAsStringAsync()); var data = await Read(r); token = data.GetProperty("csrfToken").GetString()!;
            Assert(!string.IsNullOrEmpty(token) && r.Headers.CacheControl?.NoStore == true && data.GetProperty("mode").GetString() == "S" && data.GetProperty("canPost").GetBoolean());
            Assert(data.GetProperty("lines").GetArrayLength() == 2 && !data.GetProperty("lines")[1].GetProperty("isTracked").GetBoolean()
                && data.GetProperty("balances").GetArrayLength() == 2 && data.GetProperty("products")[0].GetProperty("protectedHeld").GetString() == "0.25"
                && data.GetProperty("allocations")[0].GetProperty("expectedBalanceVersion").GetString() == "0000000000000001");
            Assert(!data.TryGetProperty("employeeId", out _) && !data.TryGetProperty("requestHash", out _) && !data.TryGetProperty("policyEvidence", out _));
            Pass("preview-projects-native-untracked-lots-holds-and-server-proposal-with-csrf-no-store");
        }
        var valid = new TransferLotSourceSaveRequest { RequestId = Guid.Parse("965f06c3-25b1-4a96-b981-bcf6a9a641ca"), Mode = "S", ExpectedRevision = 1,
            SourceVersion = new('a', 64), PolicyVersion = new('b', 16), WarehouseDate = new(2026, 11, 30), Lots = [new(100, 4, 2m, "0000000000000001")] };
        string validJson = JsonSerializer.Serialize(valid, Json);
        async Task<HttpResponseMessage> Send(string action, object? body, bool csrf = true, string? raw = null)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, Base + "/" + action) { Content = raw is null ? JsonContent.Create(body, options: Json) : new StringContent(raw, Encoding.UTF8, "application/json") };
            if (csrf) message.Headers.Add("RequestVerificationToken", token);
            return await client.SendAsync(message);
        }
        Dictionary<string, object?> Input(object? quantity = null) => new() { ["transferDetailId"] = 100, ["lotId"] = 4, ["quantity"] = quantity ?? "2", ["expectedBalanceVersion"] = "0000000000000001" };
        int before = fake.Calls;
        using (var r = await Send("Draft", valid, false)) { Assert(r.StatusCode == HttpStatusCode.BadRequest && fake.Calls == before); Pass("missing-antiforgery-does-not-reach-source"); }
        using (var message = new HttpRequestMessage(HttpMethod.Post, Base + "/Post") { Content = JsonContent.Create(new { valid.RequestId }) })
        { message.Headers.Add("RequestVerificationToken", "wrong"); using var r = await client.SendAsync(message); Assert(r.StatusCode == HttpStatusCode.BadRequest && fake.Calls == before); Pass("bad-antiforgery-does-not-reach-source-post"); }
        using (var message = new HttpRequestMessage(HttpMethod.Post, Base + "/Draft") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["RequestId"] = valid.RequestId.ToString() }) })
        { message.Headers.Add("RequestVerificationToken", token); using var r = await client.SendAsync(message); Assert(r.StatusCode == HttpStatusCode.UnsupportedMediaType && fake.Calls == before); Pass("form-cannot-replace-json-source-intent"); }
        foreach (var (name, patch) in new (string, Action<Dictionary<string, object?>>)[] {
            ("empty-request", d => d["requestId"] = Guid.Empty),("missing-mode", d => d.Remove("mode")),("numeric-mode", d => d["mode"] = 1),("lower-mode", d => d["mode"] = "s"),
            ("unknown-mode", d => d["mode"] = "R"),("missing-source", d => d.Remove("sourceVersion")),("source-newline", d => d["sourceVersion"] = new string('a',64)+"\n"),
            ("bad-policy", d => d["policyVersion"] = "x"),("default-day", d => d["warehouseDate"] = "0001-01-01"),("negative-revision", d => d["expectedRevision"] = -1),
            ("max-revision", d => d["expectedRevision"] = int.MaxValue),("missing-lots", d => d.Remove("lots")),("null-lots", d => d["lots"] = null),("empty-lots", d => d["lots"] = Array.Empty<object>()),
            ("null-item", d => d["lots"] = new object?[] { null }),("duplicate-pair", d => d["lots"] = new[] { Input(), Input() }),
            ("zero-native-id", d => { var x=Input();x["transferDetailId"]=0;d["lots"]=new[]{x}; }),
            ("zero-lot-id", d => { var x=Input();x["lotId"]=0;d["lots"]=new[]{x}; }),
            ("bad-rowversion", d => { var x=Input();x["expectedBalanceVersion"]="x";d["lots"]=new[]{x}; }),
            ("missing-rowversion", d => { var x=Input();x.Remove("expectedBalanceVersion");d["lots"]=new[]{x}; }),
            ("client-actor", d => d["employeeId"] = 999),("client-document", d => d["transferId"] = 999),("client-source-warehouse", d => d["fromWarehouseId"] = 999),
            ("client-destination-warehouse", d => d["toWarehouseId"] = 999),("client-snapshot", d => d["frozenHash"] = new string('f',64)),
            ("client-product", d => { var x=Input();x["productId"]=999;d["lots"]=new[]{x}; }),
            ("client-price", d => { var x=Input();x["unitPrice"]="0.01";d["lots"]=new[]{x}; }),
            ("client-age", d => { var x=Input();x["sourceReceivedAt"]="2000-01-01";d["lots"]=new[]{x}; }),
            ("too-many-allocations", d => d["lots"] = Enumerable.Range(1,501).Select(i=>new TransferLotSourceHttpInput(i,4,1,"0000000000000001")).ToArray()) })
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(validJson, Json)!; patch(dict); using var r = await Send("Draft", dict);
            Assert(r.StatusCode == HttpStatusCode.BadRequest && fake.Calls == before, "Malformed source reached workflow: " + name); Pass("invalid-draft-" + name);
        }
        foreach (object bad in new object[] { 2, 2.01m, "0", "-1", "+1", "01", ".1", "1.", "1.001", "1e2", "1,5", "1,000", " 1", "1 ", "NaN", "10000000000000000", "9999999999999999.999", "" })
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(validJson, Json)!; dict["lots"] = new[] { Input(bad) }; using var r = await Send("Draft", dict);
            Assert(r.StatusCode == HttpStatusCode.BadRequest && fake.Calls == before, "Lossy quantity reached workflow: " + bad); Pass("reject-noncanonical-base-quantity-" + JsonSerializer.Serialize(bad));
        }
        foreach (string raw in new[] { "null", "{", "[]", "{\"requestId\":\"bad-guid\"}" })
        { using var r = await Send("Draft", valid, raw: raw); Assert(r.StatusCode == HttpStatusCode.BadRequest && fake.Calls == before); Pass("invalid-json-or-guid-does-not-reach-source"); }
        using (var r = await Send("Post", new { requestId = Guid.Empty })) { Assert(r.StatusCode == HttpStatusCode.BadRequest && fake.Calls == before); Pass("empty-post-request-stops-before-workflow"); }
        foreach (var extra in new Dictionary<string, object?>[] { new() { ["mode"]="S" }, new() { ["lots"]=new[]{Input()} }, new() { ["employeeId"]=9 } })
        { extra["requestId"]=valid.RequestId; using var r=await Send("Post",extra);Assert(r.StatusCode==HttpStatusCode.BadRequest&&fake.Calls==before);Pass("post-cannot-replace-saved-"+extra.Keys.First()); }
        foreach (string path in new[] { "/Transfers/0/Lots/Source", "/Transfers/-1/Lots/Source", Base+"/Requests/"+Guid.Empty })
        { using var r=await client.GetAsync(path);Assert(r.StatusCode==HttpStatusCode.BadRequest&&fake.Calls==before);Pass("invalid-document-or-status-guid-stops-before-workflow"); }
        using (var r=await client.GetAsync(Base+"/Post")){Assert((r.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound)&&fake.Calls==before);Pass("get-cannot-post-source");}
        using (var r=await Send("Draft",valid))
        {var data=await Read(r);Assert(r.StatusCode==HttpStatusCode.OK&&fake.Calls==before+1&&fake.Employee=="8"&&fake.SavedId==7&&fake.Saved!.Lots![0].Quantity==2&&data.GetProperty("mode").GetString()=="S"&&data.GetProperty("revision").GetInt32()==2&&data.GetProperty("intentHash").GetString()==DefaultIntentHash(TransferLotDraftMode.Ship));Pass("valid-save-forwards-authenticated-actor-route-and-frozen-client-intent-once");}
        fake.Replay=true;
        using(var r=await Send("Draft",valid)){Assert(r.StatusCode==HttpStatusCode.OK&&(await Read(r)).GetProperty("alreadySaved").GetBoolean());Pass("saved-replay-result-is-forwarded-with-original-guid");}
        fake.Mode=TransferLotDraftMode.Move;
        using(var r=await client.GetAsync(Base)){var data=await Read(r);Assert(r.StatusCode==HttpStatusCode.OK&&data.GetProperty("mode").GetString()=="M"&&data.GetProperty("allocations").GetArrayLength()==0&&data.GetProperty("canPost").GetBoolean());Pass("internal-move-preview-keeps-physical-lot-choice-without-fabricated-dispatch-plan");}
        var move=JsonSerializer.Deserialize<Dictionary<string,object?>>(validJson,Json)!;move["mode"]="M";
        using(var r=await Send("Draft",move)){Assert(r.StatusCode==HttpStatusCode.OK&&(await Read(r)).GetProperty("mode").GetString()=="M");Pass("mode-M-intent-is-forwarded-as-internal-move");}
        using(var r=await Send("Post",new{requestId=valid.RequestId})){var data=await Read(r);Assert(r.StatusCode==HttpStatusCode.OK&&data.GetProperty("postingId").GetString()=="9007199254740993"&&data.GetProperty("mode").GetString()=="M"&&data.GetProperty("alreadyPosted").GetBoolean()&&fake.PostedRequest==valid.RequestId&&fake.PostedId==7);Pass("post-forwards-only-guid-and-keeps-opaque-bigint-and-replay-result");}
        client.DefaultRequestHeaders.Remove("X-Lot-Source-User");client.DefaultRequestHeaders.Add("X-Lot-Source-User","planner");
        using(var r=await client.GetAsync(Base)){Assert(r.StatusCode==HttpStatusCode.OK&&!(await Read(r)).GetProperty("canPost").GetBoolean());Pass("drafting-only-preview-does-not-advertise-posting-authority");}
        using(var r=await Send("Draft",valid)){Assert(r.StatusCode==HttpStatusCode.OK);Pass("drafting-only-user-can-submit-intent-for-current-server-scope-validation");}
        before=fake.Calls;
        using(var r=await Send("Post",new{requestId=valid.RequestId})){Assert(r.StatusCode==HttpStatusCode.Forbidden&&fake.Calls==before);Pass("drafting-only-user-cannot-invoke-post-workflow");}
        using(var r=await client.GetAsync(Base+"/Requests/"+valid.RequestId)){Assert(r.StatusCode==HttpStatusCode.Forbidden&&fake.Calls==before);Pass("source-status-keeps-adapter-posting-authority-contract");}
        client.DefaultRequestHeaders.Remove("X-Lot-Source-User");client.DefaultRequestHeaders.Add("X-Lot-Source-User","shipper");fake.Mode=TransferLotDraftMode.Ship;
        using(var r=await client.GetAsync(Base)){Assert(r.StatusCode==HttpStatusCode.OK&&(await Read(r)).GetProperty("canPost").GetBoolean());Pass("export-permission-can-use-source-shipment-boundary");}
        using(var r=await Send("Post",new{requestId=valid.RequestId})){Assert(r.StatusCode==HttpStatusCode.OK);Pass("export-post-is-forwarded-to-real-service-for-mode-and-scope-recheck");}
        client.DefaultRequestHeaders.Remove("X-Lot-Source-User");client.DefaultRequestHeaders.Add("X-Lot-Source-User","manager");
        fake.Reallocate=true;
        using(var r=await client.GetAsync(Base)){var data=await Read(r);Assert(r.StatusCode==HttpStatusCode.OK&&data.GetProperty("requiresSourceReallocation").GetBoolean()&&data.GetProperty("allocations").GetArrayLength()==0&&data.GetProperty("suggestedPicks")[0].GetProperty("locationId").GetInt32()==11);Pass("source-reallocation-is-returned-as-explicit-server-proposal-without-native-edit");}fake.Reallocate=false;
        fake.Large=true;
        using(var r=await client.GetAsync(Base)){var data=await Read(r);Assert(r.StatusCode==HttpStatusCode.OK&&data.GetProperty("lines")[0].GetProperty("quantity").GetString()=="9007199254740993.01"&&data.GetProperty("balances")[0].GetProperty("quantity").GetString()=="9007199254740993.01"&&data.GetProperty("allocations")[0].GetProperty("quantity").GetString()=="9007199254740993.01");Pass("large-preview-base-quantities-are-strings-with-no-JavaScript-rounding");}fake.Large=false;
        foreach(string value in new[]{"9007199254740993.01","9999999999999999.99","0.01","1.00"})
        {var dict=JsonSerializer.Deserialize<Dictionary<string,object?>>(validJson,Json)!;dict["lots"]=new[]{Input(value)};using var r=await Send("Draft",dict);Assert(r.StatusCode==HttpStatusCode.OK&&fake.Saved!.Lots![0].Quantity==decimal.Parse(value,System.Globalization.CultureInfo.InvariantCulture));Pass("exact-positive-base-decimal-reaches-workflow-"+value);}
        {var dict=JsonSerializer.Deserialize<Dictionary<string,object?>>(validJson,Json)!;dict["lots"]=Enumerable.Range(1,500).Select(i=>new TransferLotSourceHttpInput(i,4,1,"0000000000000001")).ToArray();using var r=await Send("Draft",dict);Assert(r.StatusCode==HttpStatusCode.OK&&fake.Saved!.Lots!.Count==500);Pass("500-allocation-http-intent-boundary-does-not-truncate-before-domain-validation");}
        foreach(var state in new[]{TransferLotSourceRequestState.Missing,TransferLotSourceRequestState.Saved,TransferLotSourceRequestState.Posted})
        {fake.State=state;int writes=fake.Saves+fake.Posts;using var r=await client.GetAsync(Base+"/Requests/"+valid.RequestId);var data=await Read(r);Assert(r.StatusCode==HttpStatusCode.OK&&r.Headers.CacheControl?.NoStore==true&&data.GetProperty("state").GetString()==state.ToString().ToLowerInvariant()&&data.GetProperty("mode").GetString()=="S"&&fake.StatusId==7&&fake.StatusRequest==valid.RequestId&&fake.Saves+fake.Posts==writes);if(state==TransferLotSourceRequestState.Posted)Assert(data.GetProperty("postingId").GetString()=="9007199254740993");Assert(state==TransferLotSourceRequestState.Missing?data.GetProperty("intentHash").ValueKind==JsonValueKind.Null:data.GetProperty("intentHash").GetString()==DefaultIntentHash(TransferLotDraftMode.Ship));Pass("get-status-"+state+"-does-not-call-save-or-post");}
        foreach(var (code,status) in new[]{("REQUEST",400),("REQUEST_REUSE",409),("NO_DRAFT",409),("STALE_SOURCE",409),("STALE_POLICY",409),("STALE_REVISION",409),("STALE_DAY",409),("STALE_ALLOCATION",409),("REALLOCATION",409),("OPENING",409),("RECONCILIATION",409),("BALANCE",409),("STALE_BALANCE",409),("DESTINATION_CAPACITY",409),("HOLDS",409),("INSUFFICIENT_BALANCE",409),("LOT_INPUT",409),("QUANTITY",409),("TOTAL",409),("AUDIT",500),("UNKNOWN_INTERNAL",500)})
        {fake.Failure=new TransferLotValidationException(code,"private diagnostic");before=fake.Calls;using var r=await Send("Post",new{requestId=valid.RequestId});var data=await Read(r);Assert((int)r.StatusCode==status&&fake.Calls==before+1);if(status==500)Assert(data.GetProperty("code").GetString()=="SOURCE_UNCONFIRMED"&&!data.GetProperty("detail").GetString()!.Contains("private"));Pass("failure-"+code+"-is-distinct-and-never-automatically-retried");}
        foreach(string action in new[]{"preview","save","post","status"})
        {fake.Failure=new UnauthorizedAccessException("current SQL assignment revoked");using var r=action switch{"preview"=>await client.GetAsync(Base),"save"=>await Send("Draft",valid),"post"=>await Send("Post",new{requestId=valid.RequestId}),_=>await client.GetAsync(Base+"/Requests/"+valid.RequestId)};Assert(r.StatusCode==HttpStatusCode.Forbidden);Pass("workflow-revoked-authority-is-forbidden-for-"+action);}
        fake.Failure=new InvalidOperationException("password or private SQL text");
        using(var r=await Send("Post",new{requestId=valid.RequestId})){Assert(r.StatusCode==HttpStatusCode.InternalServerError&&!(await r.Content.ReadAsStringAsync()).Contains("password"));Pass("internal-error-does-not-leak-diagnostics-or-invent-success");}fake.Failure=null;
        foreach(var result in new[]{new TransferLotDraftResult(Guid.Empty,7,TransferLotDraftMode.Ship,2,false),new(valid.RequestId,9,TransferLotDraftMode.Ship,2,false),new(valid.RequestId,7,TransferLotDraftMode.Move,2,false),new(valid.RequestId,7,TransferLotDraftMode.Ship,0,false)})
        {fake.SavedOverride=result;using var r=await Send("Draft",valid);Assert(r.StatusCode==HttpStatusCode.InternalServerError);Pass("inconsistent-saved-outcome-cannot-report-success");}fake.SavedOverride=null;
        foreach(var result in new[]{new TransferLotSourcePostingResult(Guid.Empty,7,TransferLotDraftMode.Ship,1,false),new(valid.RequestId,9,TransferLotDraftMode.Ship,1,false),new(valid.RequestId,7,TransferLotDraftMode.Ship,0,false),new(valid.RequestId,7,(TransferLotDraftMode)99,1,false)})
        {fake.PostedOverride=result;using var r=await Send("Post",new{requestId=valid.RequestId});Assert(r.StatusCode==HttpStatusCode.InternalServerError);Pass("inconsistent-posted-outcome-cannot-report-success");}fake.PostedOverride=null;
        foreach(var result in new[]{new TransferLotSourceRequestStatus(valid.RequestId,7,TransferLotDraftMode.Ship,(TransferLotSourceRequestState)99,null,null),new(valid.RequestId,7,TransferLotDraftMode.Ship,TransferLotSourceRequestState.Missing,1,null),new(valid.RequestId,7,TransferLotDraftMode.Ship,TransferLotSourceRequestState.Saved,0,null),new(valid.RequestId,7,TransferLotDraftMode.Ship,TransferLotSourceRequestState.Posted,1,null),new(Guid.Empty,7,TransferLotDraftMode.Ship,TransferLotSourceRequestState.Saved,1,null),new(valid.RequestId,9,TransferLotDraftMode.Ship,TransferLotSourceRequestState.Saved,1,null),new(valid.RequestId,7,(TransferLotDraftMode)99,TransferLotSourceRequestState.Saved,1,null)})
        {fake.StatusOverride=result;using var r=await client.GetAsync(Base+"/Requests/"+valid.RequestId);Assert(r.StatusCode==HttpStatusCode.InternalServerError);Pass("inconsistent-status-outcome-remains-unconfirmed");}fake.StatusOverride=null;
        foreach(var (state,hash) in new (TransferLotSourceRequestState,string?)[]{(TransferLotSourceRequestState.Missing,new('a',64)),(TransferLotSourceRequestState.Saved,null),(TransferLotSourceRequestState.Posted,null),(TransferLotSourceRequestState.Saved,new('a',63)),(TransferLotSourceRequestState.Saved,new('x',64))})
        {fake.StatusOverride=new(valid.RequestId,7,TransferLotDraftMode.Ship,state,state==TransferLotSourceRequestState.Missing?null:2,state==TransferLotSourceRequestState.Posted?9007199254740993L:null,hash);using var r=await client.GetAsync(Base+"/Requests/"+valid.RequestId);Assert(r.StatusCode==HttpStatusCode.InternalServerError);Pass("status-intent-hash-shape-must-match-"+state+"-"+(hash?.Length.ToString()??"null"));}fake.StatusOverride=null;
        fake.BadPreview=true;
        using(var r=await client.GetAsync(Base)){Assert(r.StatusCode==HttpStatusCode.InternalServerError);Pass("preview-for-another-document-cannot-be-displayed-as-current");}fake.BadPreview=false;
        var services=new ServiceCollection();services.AddLogging();services.AddDbContext<WarehouseDbContext>(o=>o.UseSqlServer("Server=invalid-source-registration;Database=QuanLyKho_Integration_Lots_Source_Http;Integrated Security=True;TrustServerCertificate=True"));services.AddTransferLotSourceHttp();
        using(var provider=services.BuildServiceProvider())using(var scope=provider.CreateScope())
        {
            var real=scope.ServiceProvider.GetRequiredService<ITransferLotSourceWorkflow>();Assert(real is TransferLotSourceHttpWorkflow);Pass("production-registration-resolves-real-source-adapter-workflow");
            var anonymous=new ClaimsPrincipal(new ClaimsIdentity());
            foreach(string action in new[]{"preview","save","post","status"})
            {
                try{switch(action){case "preview":await real.PreviewAsync(anonymous,7,default);break;case "save":await real.SaveAsync(anonymous,7,valid,default);break;case "post":await real.PostAsync(anonymous,7,valid.RequestId,default);break;default:await real.GetStatusAsync(anonymous,7,valid.RequestId,default);break;}throw new Exception("Expected real source adapter guard");}catch(UnauthorizedAccessException){}
                Assert(scope.ServiceProvider.GetRequiredService<WarehouseDbContext>().Database.GetDbConnection().State==ConnectionState.Closed);Pass("real-workflow-"+action+"-delegates-to-service-auth-guard-without-SQL");
            }
        }
        using(var scope=factory.Services.CreateScope())Assert(scope.ServiceProvider.GetRequiredService<WarehouseDbContext>().Database.GetDbConnection().State==ConnectionState.Closed);
        foreach(var (mode,lots) in new (string,List<TransferLotSourceHttpInput>)[]{("S",[new(100,4,2,"0000000000000001")]),("M",[new(101,6,.1m,"abcdef0123456789"),new(100,4,1.00m,"0000000000000001")]),("S",[new(100,4,9999999999999999.99m,"0000000000000001")]),("M",Enumerable.Range(1,500).Reverse().Select(i=>new TransferLotSourceHttpInput(i,4,(i%100+1)/100m,"0000000000000001")).ToList())})
        {
            var payload=new TransferLotSourceSaveRequest{RequestId=valid.RequestId,Mode=mode,ExpectedRevision=1,SourceVersion=new('a',64),PolicyVersion=new('b',16),WarehouseDate=new(2026,11,30),Lots=lots};
            string hash=TransferLotDraftRequest.Hash(mode=="M"?TransferLotDraftMode.Move:TransferLotDraftMode.Ship,7,1,payload.SourceVersion,payload.PolicyVersion,payload.WarehouseDate,lots.Select(x=>new TransferLotDraftInput(x.TransferDetailId,x.LotId,x.Quantity,x.ExpectedBalanceVersion)).ToArray());
            Console.WriteLine("LOT-SOURCE-INTENT-VECTOR "+JsonSerializer.Serialize(new{TransferId=7,Payload=payload,ExpectedHash=hash},Json));
        }
        Console.WriteLine($"LOT-SOURCE-HTTP-COMPLETE {passed}/{passed}. Real MVC/TestServer with recording fake and test authentication; no SQL, source browser, role, rollback or T06 acceptance.");
        return 0;
    }

    private static string DefaultIntentHash(TransferLotDraftMode mode)=>TransferLotDraftRequest.Hash(mode,7,1,new('a',64),new('b',16),new(2026,11,30),[new(100,4,2,"0000000000000001")]);

    private static WebApplicationFactory<global::Program> Factory(string? flag,string catalog,RecordingWorkflow fake,string? receiveFlag=null)=>new WebApplicationFactory<global::Program>().WithWebHostBuilder(host=>
    {
        host.UseEnvironment("Development");host.UseContentRoot(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../..")));
        string connection=new SqlConnectionStringBuilder{DataSource="127.0.0.1,1",InitialCatalog=catalog,IntegratedSecurity=true,TrustServerCertificate=true,ConnectTimeout=1}.ConnectionString;
        host.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(new Dictionary<string,string?>{["ConnectionStrings:DefaultConnection"]=connection,[TransferLotSourceHttpGate.ConfigurationKey]=flag,[TransferLotReceiveHttpGate.ConfigurationKey]=receiveFlag}));
        host.ConfigureTestServices(services=>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();services.Configure<KeyManagementOptions>(o=>o.XmlRepository=new TestKeyRepository());
            services.RemoveAll<WarehouseDbContext>();services.AddScoped(_=>new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options));
            services.RemoveAll<ITransferLotSourceWorkflow>();services.AddSingleton<ITransferLotSourceWorkflow>(fake);
            services.AddAuthentication(o=>{o.DefaultAuthenticateScheme="LotSourceBoundary";o.DefaultChallengeScheme="LotSourceBoundary";o.DefaultForbidScheme="LotSourceBoundary";}).AddScheme<AuthenticationSchemeOptions,TestAuthentication>("LotSourceBoundary",_=>{});
            services.AddLogging(b=>b.ClearProviders().AddConsole().SetMinimumLevel(LogLevel.Error));
        });
    });
    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            string mode=Request.Headers["X-Lot-Source-User"].ToString();if(string.IsNullOrEmpty(mode))return Task.FromResult(AuthenticateResult.NoResult());
            var claims=new List<Claim>{new(ClaimTypes.NameIdentifier,"8"),new(ClaimTypes.Name,"source-boundary-test")};
            if(mode!="no-read")claims.Add(new(Access.PermissionClaim,Access.WarehouseRead));
            if(mode=="manager")claims.Add(new(Access.PermissionClaim,Access.PostTransfer));
            else if(mode=="shipper")claims.Add(new(Access.PermissionClaim,Access.Export));
            else if(mode=="receiver")claims.Add(new(Access.PermissionClaim,Access.Receive));
            else if(mode!="reader")claims.Add(new(Access.PermissionClaim,Access.Transfer));
            if(mode=="admin-no-employee")claims.Add(new(ClaimTypes.Role,Access.Admin));
            if(mode is not ("no-employee" or "admin-no-employee"))claims.Add(new(Access.EmployeeClaim,mode=="bad-employee"?"-1":"8"));
            claims.Add(new(Access.WarehouseClaim,"1"));claims.Add(new(Access.WarehouseClaim,"2"));
            return Task.FromResult(AuthenticateResult.Success(new(new(new ClaimsIdentity(claims,Scheme.Name)),Scheme.Name)));
        }
    }
    private sealed class TestKeyRepository:IXmlRepository
    {
        private readonly List<XElement> elements=[];
        public IReadOnlyCollection<XElement> GetAllElements(){lock(elements)return elements.Select(x=>new XElement(x)).ToArray();}
        public void StoreElement(XElement element,string friendlyName){lock(elements)elements.Add(new XElement(element));}
    }
    private sealed class RecordingWorkflow:ITransferLotSourceWorkflow
    {
        public int Calls,Saves,Posts,SavedId,PostedId,StatusId;public string? Employee;public Guid PostedRequest,StatusRequest;
        public bool Replay,Large,Reallocate,BadPreview;public TransferLotDraftMode Mode=TransferLotDraftMode.Ship;public TransferLotSourceRequestState State;
        public Exception? Failure;public TransferLotSourceSaveRequest? Saved;public TransferLotDraftResult? SavedOverride;public TransferLotSourcePostingResult? PostedOverride;public TransferLotSourceRequestStatus? StatusOverride;
        private void Hit(ClaimsPrincipal user){Calls++;Employee=user.FindFirst(Access.EmployeeClaim)?.Value;if(Failure is not null)throw Failure;}
        public Task<TransferLotDraftResult> SaveAsync(ClaimsPrincipal user,int transferId,TransferLotSourceSaveRequest request,CancellationToken ct)
        {Saves++;Hit(user);Saved=request;SavedId=transferId;return Task.FromResult(SavedOverride??new(request.RequestId,transferId,request.Mode=="M"?TransferLotDraftMode.Move:TransferLotDraftMode.Ship,request.ExpectedRevision+1,Replay));}
        public Task<TransferLotSourcePostingResult> PostAsync(ClaimsPrincipal user,int transferId,Guid requestId,CancellationToken ct)
        {Posts++;Hit(user);PostedId=transferId;PostedRequest=requestId;return Task.FromResult(PostedOverride??new(requestId,transferId,Mode,9007199254740993L,Replay));}
        public Task<TransferLotSourceRequestStatus> GetStatusAsync(ClaimsPrincipal user,int transferId,Guid requestId,CancellationToken ct)
        {Hit(user);StatusId=transferId;StatusRequest=requestId;return Task.FromResult(StatusOverride??new(requestId,transferId,Mode,State,State==TransferLotSourceRequestState.Missing?null:2,State==TransferLotSourceRequestState.Posted?9007199254740993L:null,State==TransferLotSourceRequestState.Missing?null:DefaultIntentHash(Mode)));}
        public Task<TransferLotDraftPreview> PreviewAsync(ClaimsPrincipal user,int transferId,CancellationToken ct)
        {
            Hit(user);var now=new DateTimeOffset(2026,11,29,18,0,0,TimeSpan.Zero);int to=Mode==TransferLotDraftMode.Move?1:2;decimal amount=Large?9007199254740993.01m:2;
            var a=new LotReceiptIdentity(4,5,"A",null,new(2026,12,31));var b=a with{LotId=5,LotCode="B"};
            TransferLotDispatchPlan? plan=Mode==TransferLotDraftMode.Move?null:new(new(2026,11,30),Reallocate,[new(Reallocate?5:4,1,Reallocate?11:10,5,amount)],
                Reallocate?[]:[new(transferId,100,1,10,to,20,a,amount,"0000000000000001",now.AddDays(-1),false)]);
            return Task.FromResult(new TransferLotDraftPreview(Mode,new('a',64),new('b',16),1,new(2026,11,30),now,new(1,"SE Asia Standard Time",true,true,true,"private synthetic evidence"),new(BadPreview?999:transferId,1,to,"APPROVED"),
                [new(100,transferId,5,1,10,to,20,amount),new(101,transferId,6,1,10,to,20,3,false)],
                [new(10,1,false),new(11,1,false),new(20,to,false)],
                [new(a,1,10,Large?amount:6,"0000000000000001",now.AddDays(-1)),new(b,1,11,4,"0000000000000002",now.AddDays(-2))],
                new Dictionary<int,bool>{{5,true}},new Dictionary<int,decimal>{{5,.25m}},plan));
        }
    }
}
