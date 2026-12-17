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

/// <summary>Real MVC/TestServer boundary with a recording fake workflow and test-only authentication. Never opens SQL.</summary>
internal static class TransferLotReceiveHttpTests
{
    private const string Base = "/Transfers/7/Lots/Receive";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static async Task<int> RunAsync()
    {
        int passed = 0;
        void Assert(bool value, string message = "HTTP receipt assertion failed") { if (!value) throw new Exception(message); }
        void Pass(string name) { Console.WriteLine($"PASS LOT-RECEIVE-HTTP-{++passed:D2} {name}"); }
        HttpClient Client(WebApplicationFactory<global::Program> factory, string? user = "receive")
        {
            var c = factory.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
            if (user is not null) c.DefaultRequestHeaders.Add("X-Lot-Test-User", user);
            return c;
        }
        var fake = new RecordingWorkflow();
        await using var factory = Factory("true", "QuanLyKho_Integration_Lots_HttpBoundary", fake);
        using var client = Client(factory);
        async Task<JsonElement> Read(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        using (var anonymous = Client(factory, null))
        { using var r = await anonymous.GetAsync(Base); Assert(r.StatusCode == HttpStatusCode.Unauthorized && fake.Calls == 0); Pass("anonymous-is-challenged-before-workflow"); }
        foreach (string user in new[] { "reader", "no-read", "no-employee", "bad-employee", "admin-no-employee" })
        {
            using var denied = Client(factory, user); using var r = await denied.GetAsync(Base);
            Assert(r.StatusCode == HttpStatusCode.Forbidden && fake.Calls == 0, $"Permission/employee guard: {user}; actual={(int)r.StatusCode}; calls={fake.Calls}"); Pass("current-claims-deny-" + user);
        }
        foreach (var (flag, catalog) in new (string?, string)[] {
            (null,"QuanLyKho_Integration_Lots_HttpBoundary"),("false","QuanLyKho_Integration_Lots_HttpBoundary"),("not-a-bool","QuanLyKho_Integration_Lots_HttpBoundary"),
            ("true","QuanLyKho_Integration_Demo"),("true","QuanLyKho"),("true","QuanLyKho_Integration_Lots_"),("true","xQuanLyKho_Integration_Lots_HttpBoundary"),("true","QuanLyKho_Integration_Lots_Http-Boundary") })
        {
            var f = new RecordingWorkflow(); await using var off = Factory(flag, catalog, f); using var c = Client(off);
            using var r = await c.GetAsync(Base); Assert(r.StatusCode == HttpStatusCode.NotFound && f.Calls == 0);
            using var scope = off.Services.CreateScope(); Assert(scope.ServiceProvider.GetRequiredService<WarehouseDbContext>().Database.GetDbConnection().State == System.Data.ConnectionState.Closed);
            Pass("off-or-nonisolation-gate-" + (flag ?? "missing") + "-" + catalog);
        }
        string token;
        using (var r = await client.GetAsync(Base))
        {
            Assert(r.StatusCode == HttpStatusCode.OK, $"Preview status={(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}"); var data = await Read(r); token = data.GetProperty("csrfToken").GetString()!;
            Assert(!string.IsNullOrEmpty(token) && r.Headers.CacheControl?.NoStore == true && data.GetProperty("lines").GetArrayLength() == 2 && data.GetProperty("origins").GetArrayLength() == 2);
            Assert(data.GetProperty("origins")[0].GetProperty("pending").GetString() == "1" && data.GetProperty("origins")[1].GetProperty("pending").GetString() == "0");
            Assert(data.GetProperty("sourceVersion").GetString() == new string('a',64) && !data.GetProperty("canConfirmLoss").GetBoolean());
            Assert(!data.TryGetProperty("authority",out _) && !data.TryGetProperty("destinationBalances",out _) && !data.TryGetProperty("employeeId",out _));
            Pass("preview-projects-only-needed-business-fields-correct-lot-pending-and-antiforgery-no-store");
        }
        var valid = new TransferLotReceiveSaveRequest { RequestId = Guid.Parse("11111111-2222-3333-4444-555555555555"), ExpectedRevision = 1, SourceVersion = new('a',64), PolicyVersion = new('b',16), WarehouseDate = new(2026,11,30), NativeLines = [new(100,1,0)], Lots = [new(1000,1,0)], Note = "partial" };
        async Task<HttpResponseMessage> Send(string action, object body, bool csrf = true, string? raw = null)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, Base + "/" + action) { Content = raw is null ? JsonContent.Create(body, options: Json) : new StringContent(raw,Encoding.UTF8,"application/json") };
            if (csrf) message.Headers.Add("RequestVerificationToken",token);
            return await client.SendAsync(message);
        }
        int calls = fake.Calls;
        using (var r = await Send("Draft",valid, false)) { Assert(r.StatusCode == HttpStatusCode.BadRequest && fake.Calls == calls); Pass("missing-antiforgery-is-rejected"); }
        using (var message = new HttpRequestMessage(HttpMethod.Post,Base+"/Post") { Content = JsonContent.Create(new { requestId=valid.RequestId }) })
        { message.Headers.Add("RequestVerificationToken","invalid"); using var r = await client.SendAsync(message); Assert(r.StatusCode == HttpStatusCode.BadRequest && fake.Calls == calls); Pass("invalid-antiforgery-is-rejected"); }
        using (var message = new HttpRequestMessage(HttpMethod.Post,Base+"/Draft") { Content = new FormUrlEncodedContent(new Dictionary<string,string> { ["RequestId"] = valid.RequestId.ToString() }) })
        { message.Headers.Add("RequestVerificationToken",token); using var r = await client.SendAsync(message); Assert(r.StatusCode == HttpStatusCode.UnsupportedMediaType && fake.Calls == calls); Pass("form-payload-cannot-reach-json-intent-boundary"); }
        foreach (var (name, patch) in new (string, Action<Dictionary<string,object?>>)[] {
            ("empty-guid",d=>d["requestId"]=Guid.Empty),("missing-source",d=>d.Remove("sourceVersion")),("bad-policy",d=>d["policyVersion"]="bad"),
            ("default-day",d=>d["warehouseDate"]="0001-01-01"),("negative-revision",d=>d["expectedRevision"]=-1),("max-revision",d=>d["expectedRevision"]=int.MaxValue),
            ("missing-native",d=>d.Remove("nativeLines")),("null-native",d=>d["nativeLines"]=null),("empty-native",d=>d["nativeLines"]=Array.Empty<object>()),
            ("missing-lots",d=>d.Remove("lots")),("null-lots",d=>d["lots"]=null),("null-native-item",d=>d["nativeLines"]=new object?[]{null}),("null-lot-item",d=>d["lots"]=new object?[]{null}),
            ("negative-amount",d=>d["nativeLines"]=new[]{new TransferLotReceiveHttpNativeInput(100,-1,0)}),("fractional-base-unit",d=>d["lots"]=new[]{new TransferLotReceiveHttpLotInput(1000,1.001m,0)}),
            ("zero-pair",d=>d["lots"]=new[]{new TransferLotReceiveHttpLotInput(1000,0,0)}),("duplicate-native",d=>d["nativeLines"]=new[]{new TransferLotReceiveHttpNativeInput(100,1,0),new(100,1,0)}),
            ("too-many-native",d=>d["nativeLines"]=Enumerable.Range(1,51).Select(i=>new TransferLotReceiveHttpNativeInput(i,1,0)).ToArray()),
            ("too-many-lots",d=>d["lots"]=Enumerable.Range(1,501).Select(i=>new TransferLotReceiveHttpLotInput(i,1,0)).ToArray()),
            ("long-note",d=>d["note"]=new string('x',251)),("client-actor",d=>d["employeeId"]=999),("client-document",d=>d["transferId"]=999),
            ("client-warehouse",d=>d["toWarehouseId"]=999),("client-snapshot",d=>d["frozenHash"]=new string('f',64)) })
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string,object?>>(JsonSerializer.Serialize(valid,Json),Json)!; patch(dict);
            using var r = await Send("Draft",dict); Assert(r.StatusCode == HttpStatusCode.BadRequest && fake.Calls == calls, "Malformed intent reached workflow: " + name); Pass("invalid-draft-" + name);
        }
        foreach (string raw in new[]{"null","{","{\"requestId\":\"not-a-guid\"}"})
        { using var r = await Send("Draft",valid,raw:raw); Assert(r.StatusCode==HttpStatusCode.BadRequest&&fake.Calls==calls);Pass("invalid-json-or-guid-before-workflow"); }
        using(var r=await Send("Post",new{requestId=Guid.Empty})){Assert(r.StatusCode==HttpStatusCode.BadRequest&&fake.Calls==calls);Pass("empty-post-guid-before-workflow");}
        using(var r=await Send("Post",new{requestId=valid.RequestId,quantity=2})){Assert(r.StatusCode==HttpStatusCode.BadRequest&&fake.Calls==calls);Pass("posting-cannot-replace-the-saved-quantity");}
        using(var r=await client.GetAsync("/Transfers/0/Lots/Receive")){Assert(r.StatusCode==HttpStatusCode.BadRequest&&fake.Calls==calls);Pass("invalid-route-document-before-workflow");}
        using(var r=await client.GetAsync(Base+"/Post")){Assert((r.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound)&&fake.Calls==calls,$"GET Post status={(int)r.StatusCode}; calls={fake.Calls}/{calls}; {await r.Content.ReadAsStringAsync()}");Pass("get-cannot-post-a-receipt");}
        var loss = new { valid.RequestId, valid.ExpectedRevision, valid.SourceVersion, valid.PolicyVersion, valid.WarehouseDate, NativeLines = new[]{new TransferLotReceiveHttpNativeInput(100,0,.5m)}, Lots = Array.Empty<TransferLotReceiveHttpLotInput>(), Note="loss" };
        using(var r=await Send("Draft",loss)){Assert(r.StatusCode==HttpStatusCode.Forbidden&&fake.Calls==calls);Pass("ordinary-receiver-cannot-submit-loss-even-on-untracked-native-line");}
        using(var r=await Send("Draft",valid))
        {Assert(r.StatusCode==HttpStatusCode.OK&&fake.Calls==calls+1);var result=await Read(r);Assert(result.GetProperty("requestId").GetGuid()==valid.RequestId&&fake.SavedId==7&&fake.Saved!.RequestId==valid.RequestId&&fake.Employee=="8"&&fake.Saved.NativeLines![0].Quantity==1&&fake.Saved.NativeLines[0].LostQuantity==0);Pass("valid-save-forwards-route-intent-and-authenticated-actor-once");}
        fake.Replay = true;
        using(var r=await Send("Draft",valid)){Assert(r.StatusCode==HttpStatusCode.OK&&(await Read(r)).GetProperty("alreadySaved").GetBoolean());Pass("already-saved-result-is-forwarded-with-original-request");}
        using(var r=await Send("Post",new{requestId=valid.RequestId}))
        {Assert(r.StatusCode==HttpStatusCode.OK);var p=await Read(r);Assert(p.GetProperty("requestId").GetGuid()==valid.RequestId&&p.GetProperty("postingId").GetString()=="200"&&p.GetProperty("alreadyPosted").GetBoolean()&&fake.PostedId==7&&fake.PostedRequest==valid.RequestId);Pass("post-forwards-only-stored-request-and-preserves-replay-result");}
        foreach(var (code,status) in new[]{("STALE_SOURCE",409),("STALE_POLICY",409),("STALE_DAY",409),("STALE_REVISION",409),("REQUEST_REUSE",409),("NO_DRAFT",409),("LEGACY_AGE",409),("AUDIT",500),("UNKNOWN_INTERNAL",500)})
        {
            fake.Failure=new TransferLotValidationException(code,"private technical details");int before=fake.Calls;using var r=await Send("Post",new{requestId=valid.RequestId});var data=await Read(r);
            Assert((int)r.StatusCode==status&&fake.Calls==before+1);if(status==500)Assert(!data.GetProperty("detail").GetString()!.Contains("private"));Pass("failure-"+code+"-has-distinct-status-and-no-automatic-retry");
        }
        fake.Failure=new UnauthorizedAccessException("assignment revoked");
        using(var r=await Send("Post",new{requestId=valid.RequestId})){Assert(r.StatusCode==HttpStatusCode.Forbidden);Pass("current-workflow-authority-denial-is-forbidden");}
        fake.Failure=new InvalidOperationException("server password or SQL details");
        using(var r=await Send("Post",new{requestId=valid.RequestId})){Assert(r.StatusCode==HttpStatusCode.InternalServerError&&!(await r.Content.ReadAsStringAsync()).Contains("password"));Pass("internal-failure-stays-server-error-without-leaking-details");}
        fake.Failure=null;client.DefaultRequestHeaders.Remove("X-Lot-Test-User");client.DefaultRequestHeaders.Add("X-Lot-Test-User","manager");
        using(var r=await Send("Draft",loss)){Assert(r.StatusCode==HttpStatusCode.OK&&fake.Saved!.NativeLines![0].LostQuantity==.5m&&fake.Saved.Lots!.Count==0);Pass("manager-loss-intent-reaches-service-for-both-warehouse-revalidation");}
        string exactRaw=JsonSerializer.Serialize(valid,Json).Replace("\"shipmentItemId\":\"1000\"","\"shipmentItemId\":\"9007199254740993\"").Replace("\"quantity\":1","\"quantity\":\"9007199254740993.01\"");
        using(var r=await Send("Draft",valid,raw:exactRaw)){Assert(r.StatusCode==HttpStatusCode.OK&&fake.Saved!.Lots![0].ShipmentItemId==9007199254740993L&&fake.Saved.Lots[0].Quantity==9007199254740993.01m&&fake.Saved.NativeLines![0].Quantity==9007199254740993.01m);Pass("string-origin-and-base-quantity-beyond-JavaScript-safe-range-arrive-exactly");}
        int beforeNumeric=fake.Calls;
        using(var r=await Send("Draft",valid,raw:exactRaw.Replace("\"shipmentItemId\":\"9007199254740993\"","\"shipmentItemId\":9007199254740993"))){Assert(r.StatusCode==HttpStatusCode.BadRequest&&fake.Calls==beforeNumeric);Pass("numeric-bigint-origin-is-rejected-before-workflow");}
        foreach(string invalid in new[]{"09007199254740993","1.0","-1","9223372036854775808"})
        {using var rr=await Send("Draft",valid,raw:exactRaw.Replace("\"shipmentItemId\":\"9007199254740993\"","\"shipmentItemId\":\""+invalid+"\""));Assert(rr.StatusCode==HttpStatusCode.BadRequest&&fake.Calls==beforeNumeric);Pass("noncanonical-or-out-of-range-string-origin-"+invalid);}
        fake.LargeValues=true;
        using(var r=await client.GetAsync(Base)){Assert(r.StatusCode==HttpStatusCode.OK);var p=await Read(r);Assert(p.GetProperty("origins")[0].GetProperty("shipmentItemId").GetString()=="9007199254740993"&&p.GetProperty("origins")[0].GetProperty("shipped").GetString()=="9007199254740993.01"&&p.GetProperty("lines")[0].GetProperty("pending").GetString()=="9007199254740994.01");Pass("preview-bigint-identities-and-all-base-quantities-are-lossless-JSON-strings");}
        using(var r=await Send("Post",new{requestId=valid.RequestId})){Assert(r.StatusCode==HttpStatusCode.OK&&(await Read(r)).GetProperty("postingId").GetString()=="9007199254740993");Pass("posted-bigint-identity-is-a-lossless-JSON-string");}
        int statusSaves=fake.Saves,statusPosts=fake.Posts;
        async Task<HttpResponseMessage> Status(Guid? request=null,int id=7)=>await client.GetAsync($"/Transfers/{id}/Lots/Receive/Requests/{request??valid.RequestId}");
        foreach(var state in new[]{TransferLotReceiveRequestState.Missing,TransferLotReceiveRequestState.Saved,TransferLotReceiveRequestState.Posted})
        {
            fake.StatusState=state;using var rr=await Status();Assert(rr.StatusCode==HttpStatusCode.OK&&rr.Headers.CacheControl?.NoStore==true);var data=await Read(rr);
            Assert(data.GetProperty("requestId").GetGuid()==valid.RequestId&&data.GetProperty("transferId").GetInt32()==7&&data.GetProperty("state").GetString()==state.ToString().ToLowerInvariant()&&fake.StatusRequest==valid.RequestId&&fake.StatusId==7);
            if(state==TransferLotReceiveRequestState.Posted)Assert(data.GetProperty("postingId").GetString()=="9007199254740993");else Assert(data.GetProperty("postingId").ValueKind==JsonValueKind.Null);
            Assert(!data.TryGetProperty("nativeLines",out _)&&!data.TryGetProperty("employeeId",out _));Pass("status-get-without-csrf-projects-"+state+"-and-keeps-bigint-exact");
        }
        int statusCalls=fake.Calls;
        using(var rr=await client.GetAsync(Base+"/Requests/not-a-guid")){Assert(rr.StatusCode==HttpStatusCode.NotFound&&fake.Calls==statusCalls);Pass("invalid-status-guid-route-does-not-reach-workflow");}
        using(var rr=await Status(Guid.Empty)){Assert(rr.StatusCode==HttpStatusCode.BadRequest&&fake.Calls==statusCalls);Pass("empty-status-guid-does-not-reach-workflow");}
        using(var rr=await Status(id:0)){Assert(rr.StatusCode==HttpStatusCode.BadRequest&&fake.Calls==statusCalls);Pass("invalid-status-document-does-not-reach-workflow");}
        fake.Failure=new UnauthorizedAccessException("revoked current assignment");
        using(var rr=await Status()){Assert(rr.StatusCode==HttpStatusCode.Forbidden);Pass("status-cannot-hide-current-authority-denial");}
        fake.Failure=new TransferLotValidationException("AUDIT","private receipt audit details");
        using(var rr=await Status()){Assert(rr.StatusCode==HttpStatusCode.InternalServerError&&!(await rr.Content.ReadAsStringAsync()).Contains("private receipt"));Pass("status-audit-failure-is-unconfirmed-not-missing-or-posted");}
        fake.Failure=new TransferLotValidationException("REQUEST_REUSE","another actor or document");
        using(var rr=await Status()){Assert(rr.StatusCode==HttpStatusCode.Conflict);Pass("status-request-owner-mismatch-is-a-conflict");}
        fake.Failure=null;fake.StatusOverride=new(valid.RequestId,7,(TransferLotReceiveRequestState)999,null,null,null);
        using(var rr=await Status()){Assert(rr.StatusCode==HttpStatusCode.InternalServerError);Pass("unknown-status-cannot-be-reported-as-a-successful-reconciliation");}
        fake.StatusOverride=new(valid.RequestId,7,TransferLotReceiveRequestState.Missing,null,200,20);
        using(var rr=await Status()){Assert(rr.StatusCode==HttpStatusCode.InternalServerError);Pass("contradictory-missing-with-posting-identifiers-is-unconfirmed");}
        fake.StatusOverride=new(valid.RequestId,999,TransferLotReceiveRequestState.Saved,1,null,null);
        using(var rr=await Status()){Assert(rr.StatusCode==HttpStatusCode.InternalServerError);Pass("status-for-another-document-is-never-used-for-recovery");}
        fake.StatusOverride=null;Assert(fake.Saves==statusSaves&&fake.Posts==statusPosts);Pass("all-status-requests-use-read-method-only-without-save-post-or-retry");
        using(var scope=factory.Services.CreateScope())Assert(scope.ServiceProvider.GetRequiredService<WarehouseDbContext>().Database.GetDbConnection().State==System.Data.ConnectionState.Closed);
        var services=new ServiceCollection();services.AddLogging();services.AddDbContext<WarehouseDbContext>(o=>o.UseSqlServer("Server=127.0.0.1,1;Database=QuanLyKho_Integration_Lots_HttpBoundary;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=1"));services.AddTransferLotReceiveHttp();
        using(var provider=services.BuildServiceProvider()){using var scope=provider.CreateScope();Assert(scope.ServiceProvider.GetRequiredService<ITransferLotReceiveWorkflow>() is TransferLotReceiveHttpWorkflow);}
        Pass("production-di-resolves-real-adapter-and-all-test-connections-remain-closed");
        Console.WriteLine($"LOT-RECEIVE-HTTP-COMPLETE {passed}/{passed}. TestServer + recording workflow only; no SQL, native posting, database role, browser UI, device or T06 acceptance.");return 0;
    }

    private static WebApplicationFactory<global::Program> Factory(string? flag,string catalog,RecordingWorkflow fake) => new WebApplicationFactory<global::Program>().WithWebHostBuilder(host=>
    {
        host.UseEnvironment("Development");host.UseContentRoot(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../..")));
        host.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(new Dictionary<string,string?>{
            ["ConnectionStrings:DefaultConnection"]=new SqlConnectionStringBuilder{DataSource="127.0.0.1,1",InitialCatalog=catalog,IntegratedSecurity=true,TrustServerCertificate=true,ConnectTimeout=1}.ConnectionString,
            [TransferLotReceiveHttpGate.ConfigurationKey]=flag}));
        host.ConfigureTestServices(services=>{
            // Test cookies/CSRF use per-host in-memory keys, never the desktop user's key directory.
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.Configure<KeyManagementOptions>(o=>o.XmlRepository=new TestKeyRepository());
            // Program captures its connection string before the test host configuration callback.
            // Resolve only this explicit closed metadata-only connection in boundary tests.
            services.RemoveAll<WarehouseDbContext>();
            services.AddScoped(_=>new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(
                new SqlConnectionStringBuilder{DataSource="127.0.0.1,1",InitialCatalog=catalog,IntegratedSecurity=true,TrustServerCertificate=true,ConnectTimeout=1}.ConnectionString).Options));
            services.RemoveAll<ITransferLotReceiveWorkflow>();services.AddSingleton<ITransferLotReceiveWorkflow>(fake);
            services.AddAuthentication(o=>{o.DefaultAuthenticateScheme="LotBoundaryTest";o.DefaultChallengeScheme="LotBoundaryTest";o.DefaultForbidScheme="LotBoundaryTest";}).AddScheme<AuthenticationSchemeOptions,TestAuthentication>("LotBoundaryTest",_=>{});
            services.AddLogging(b=>b.ClearProviders().AddConsole().SetMinimumLevel(LogLevel.Error));
        });
    });
    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            string mode=Request.Headers["X-Lot-Test-User"].ToString();if(string.IsNullOrEmpty(mode))return Task.FromResult(AuthenticateResult.NoResult());
            var claims=new List<Claim>{new(ClaimTypes.NameIdentifier,"8"),new(ClaimTypes.Name,"lot-boundary-test")};
            if(mode!="no-read")claims.Add(new(Access.PermissionClaim,Access.WarehouseRead));
            if(mode=="manager")claims.Add(new(Access.PermissionClaim,Access.PostTransfer));else if(mode!="reader")claims.Add(new(Access.PermissionClaim,Access.Receive));
            if(mode=="admin-no-employee")claims.Add(new(ClaimTypes.Role,Access.Admin));
            if(mode is not ("no-employee" or "admin-no-employee"))claims.Add(new(Access.EmployeeClaim,mode=="bad-employee"?"-1":"8"));
            claims.Add(new(Access.WarehouseClaim,"2"));
            return Task.FromResult(AuthenticateResult.Success(new(new(new ClaimsIdentity(claims,Scheme.Name)),Scheme.Name)));
        }
    }
    private sealed class TestKeyRepository:IXmlRepository
    {
        private readonly List<XElement> elements=[];
        public IReadOnlyCollection<XElement> GetAllElements(){lock(elements)return elements.Select(x=>new XElement(x)).ToArray();}
        public void StoreElement(XElement element,string friendlyName){lock(elements)elements.Add(new XElement(element));}
    }
    private sealed class RecordingWorkflow:ITransferLotReceiveWorkflow
    {
        public int Calls,Saves,Posts,StatusId;public bool Replay,LargeValues;public Exception? Failure;public TransferLotReceiveSaveRequest? Saved;public int SavedId,PostedId;public Guid PostedRequest,StatusRequest;public string? Employee;
        public TransferLotReceiveRequestState StatusState;public TransferLotReceiveRequestStatus? StatusOverride;
        private void Hit(ClaimsPrincipal user){Calls++;Employee=user.FindFirst(Access.EmployeeClaim)?.Value;if(Failure is not null)throw Failure;}
        public Task<TransferLotReceiveDraftResult> SaveAsync(ClaimsPrincipal user,int transferId,TransferLotReceiveSaveRequest request,CancellationToken ct){Saves++;Hit(user);Saved=request;SavedId=transferId;return Task.FromResult(new TransferLotReceiveDraftResult(request.RequestId,transferId,2,Replay));}
        public Task<TransferLotReceivePostingResult> PostAsync(ClaimsPrincipal user,int transferId,Guid requestId,CancellationToken ct){Posts++;Hit(user);PostedId=transferId;PostedRequest=requestId;return Task.FromResult(new TransferLotReceivePostingResult(requestId,transferId,LargeValues?9007199254740993L:200,20,Replay));}
        public Task<TransferLotReceiveRequestStatus> GetStatusAsync(ClaimsPrincipal user,int transferId,Guid requestId,CancellationToken ct){Hit(user);StatusId=transferId;StatusRequest=requestId;return Task.FromResult(StatusOverride??new(requestId,transferId,StatusState,StatusState==TransferLotReceiveRequestState.Missing?null:2,StatusState==TransferLotReceiveRequestState.Posted?9007199254740993L:null,StatusState==TransferLotReceiveRequestState.Posted?20:null));}
        public Task<TransferLotReceiveDraftPreview> PreviewAsync(ClaimsPrincipal user,int transferId,CancellationToken ct)
        {
            Hit(user);var now=new DateTimeOffset(2026,11,29,18,0,0,TimeSpan.Zero);var a=new LotReceiptIdentity(1,5,"A",null,new(2026,12,31));var b=a with{LotId=2,LotCode="B"};
            return Task.FromResult(new TransferLotReceiveDraftPreview(new('a',64),new('b',16),1,new(2026,11,30),now,new(2,"SE Asia Standard Time",true,false,true,"synthetic"),new(transferId,1,2,"IN_TRANSIT"),new(50,transferId,1,2,8,now.AddDays(-1)),
                [new(100,transferId,5,1,10,2,20,LargeValues?9007199254740994.01m:10),new(101,transferId,6,1,10,2,20,1,false)],[new(20,2,false)],
                [new(LargeValues?9007199254740993L:1000,50,transferId,100,1,10,2,20,a,LargeValues?9007199254740993.01m:6),new(1001,50,transferId,100,1,10,2,20,b,LargeValues?1:4)],
                LargeValues?[]:[new(200,20,transferId,100,1000,5,1,5,0,8,now,null,"partial"),new(200,20,transferId,100,1001,5,2,4,0,8,now,null,"partial")],
                [new(100,LargeValues?0:9,0,LargeValues?9007199254740994.01m:1),new(101,0,0,1)],[a,b],[],[new(5,true)],new(8,false,true,true,false)));
        }
    }
}
