using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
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

internal static class TransferLotReceiveUiRenderTests
{
    public static async Task<int> RunAsync()
    {
        string? folder=Environment.GetEnvironmentVariable("QLK_LOT_UI_ARTIFACT_DIR");
        if(string.IsNullOrWhiteSpace(folder)||!Path.IsPathFullyQualified(folder))
        {Console.Error.WriteLine("Provide an absolute empty QLK_LOT_UI_ARTIFACT_DIR for synthetic UI artifacts. No SQL sent.");return 2;}
        folder=Path.GetFullPath(folder);
        if(Directory.Exists(folder)&&Directory.EnumerateFileSystemEntries(folder).Any())throw new InvalidOperationException("Keep existing UI artifacts; choose a fresh output directory.");
        Directory.CreateDirectory(folder);
        int passed=0;var artifacts=new List<object>();int sourcePassed=0;var sourceArtifacts=new List<object>();
        void Assert(bool value,string message){if(!value)throw new Exception(message);}
        void Pass(string name){Console.WriteLine($"PASS LOT-RECEIVE-RAZOR-{++passed:D2} {name}");}
        foreach(var c in new[]{
            new Case("missing-feature",null,"QuanLyKho_Integration_Lots_Ui","receive","IN_TRANSIT",false,false),
            new Case("receiver-enabled","true","QuanLyKho_Integration_Lots_Ui","receive","IN_TRANSIT",false,true),
            new Case("manager-enabled","true","QuanLyKho_Integration_Lots_Ui","manager","IN_TRANSIT",false,true),
            new Case("demo-blocked","true","QuanLyKho_Integration_Demo","receive","IN_TRANSIT",false,false),
            new Case("reader-only","true","QuanLyKho_Integration_Lots_Ui","reader","IN_TRANSIT",false,false),
            new Case("invalid-employee","true","QuanLyKho_Integration_Lots_Ui","invalid","IN_TRANSIT",false,false),
            new Case("admin-invalid-employee","true","QuanLyKho_Integration_Lots_Ui","admin-invalid","IN_TRANSIT",false,false),
            new Case("source-only-claim","true","QuanLyKho_Integration_Lots_Ui","source-only","IN_TRANSIT",false,false),
            new Case("completed-hidden","true","QuanLyKho_Integration_Lots_Ui","manager","COMPLETED",false,false),
            new Case("unshipped-hidden","true","QuanLyKho_Integration_Lots_Ui","manager","APPROVED",false,false),
            new Case("same-warehouse-hidden","true","QuanLyKho_Integration_Lots_Ui","manager","IN_TRANSIT",true,false)})
        {
            await using var factory=Factory(c);
            using var client=factory.CreateClient(new(){AllowAutoRedirect=false,BaseAddress=new("https://localhost")});
            client.DefaultRequestHeaders.Add("X-Lot-Ui-Test-User",c.User);
            using var result=await client.GetAsync($"/lot-receive-ui-fixture?state={c.State}&sameWarehouse={c.Same.ToString().ToLowerInvariant()}");
            string html=await result.Content.ReadAsStringAsync();
            Assert(result.StatusCode==HttpStatusCode.OK,$"Razor fixture failed {c.Name}: {(int)result.StatusCode} {html[..Math.Min(html.Length,600)]}");
            bool hasReceiveUi=html.Contains("data-lot-receive ");
            string gateEvidence=string.Join(" | ",System.Text.RegularExpressions.Regex.Matches(html,".{0,100}data-lot-[a-z-]+.{0,120}").Select(x=>x.Value));
            Assert(hasReceiveUi==c.Visible,$"UI gate mismatch {c.Name}: expected={c.Visible}, actual={hasReceiveUi}, transfer={c.State}, same={c.Same}, user={c.User}; sourceEnabled={html.Contains("data-lot-source ")}; rendered={gateEvidence}");
            Assert(html.Contains("/js/lot-receive.js")==c.Visible&&html.Contains("/css/lot-receive.css")==c.Visible,$"Conditional assets mismatch {c.Name}");
            Assert(html.Contains("UI-LOT-RECEIVE")&&html.Contains("data-transfer-line=\"100\""),"Native heading/line disappeared.");
            if(c.Name is "missing-feature" or "receiver-enabled" or "manager-enabled" or "demo-blocked")
                Assert(html.Contains("name=\"requestId\"")&&html.Contains("name=\"Lines[0].Quantity\"")&&html.Contains("Ghi nhận đợt nhận"),"Native receipt form changed.");
            if(c.Visible)
                Assert(html.Contains("data-api=\"/Transfers/7/Lots/Receive\"")&&html.Contains("data-lot-labels")&&html.Contains("data-lot-error role=\"alert\" tabindex=\"-1\""),"Accessible client contract missing.");
            using(var scope=factory.Services.CreateScope())Assert(scope.ServiceProvider.GetRequiredService<WarehouseDbContext>().Database.GetDbConnection().State==System.Data.ConnectionState.Closed,"Razor opened SQL.");
            string path=Path.Combine(folder,c.Name+".html");await File.WriteAllTextAsync(path,html);artifacts.Add(new{c.Name,c.Visible,Path=path});Pass(c.Name);
        }
        string? sourceFolder=Environment.GetEnvironmentVariable("QLK_LOT_SOURCE_UI_ARTIFACT_DIR");
        if(string.IsNullOrWhiteSpace(sourceFolder)||!Path.IsPathFullyQualified(sourceFolder))throw new InvalidOperationException("Source UI fixture artifacts require an absolute empty QLK_LOT_SOURCE_UI_ARTIFACT_DIR.");
        sourceFolder=Path.GetFullPath(sourceFolder);
        if(Directory.Exists(sourceFolder)&&Directory.EnumerateFileSystemEntries(sourceFolder).Any())throw new InvalidOperationException("Keep existing source UI artifacts; choose a fresh output directory.");
        Directory.CreateDirectory(sourceFolder);
        foreach(var c in new[]{
            new SourceCase("source-disabled","false","QuanLyKho_Integration_Lots_Ui","manager","APPROVED",1,2),
            new SourceCase("source-manager-enabled","true","QuanLyKho_Integration_Lots_Ui","manager","APPROVED",1,2),
            new SourceCase("source-planner-enabled","true","QuanLyKho_Integration_Lots_Ui","planner","APPROVED",1,2),
            new SourceCase("source-no-read","true","QuanLyKho_Integration_Lots_Ui","source-no-read","APPROVED",1,2),
            new SourceCase("source-invalid-employee","true","QuanLyKho_Integration_Lots_Ui","source-invalid","APPROVED",1,2),
            new SourceCase("source-admin-invalid","true","QuanLyKho_Integration_Lots_Ui","source-admin-invalid","APPROVED",1,2),
            new SourceCase("source-reader","true","QuanLyKho_Integration_Lots_Ui","reader","APPROVED",1,2),
            new SourceCase("source-receive-only","true","QuanLyKho_Integration_Lots_Ui","source-receive-only","APPROVED",1,2),
            new SourceCase("source-exporter","true","QuanLyKho_Integration_Lots_Ui","source-exporter","APPROVED",1,2),
            new SourceCase("source-move-planner","true","QuanLyKho_Integration_Lots_Ui","source-move-planner","APPROVED",1,1),
            new SourceCase("source-post-only-internal","true","QuanLyKho_Integration_Lots_Ui","source-post-only","APPROVED",1,1),
            new SourceCase("source-same-warehouse-large-quantity","true","QuanLyKho_Integration_Lots_Ui","manager","APPROVED",1,1),
            new SourceCase("source-demo-blocked","true","QuanLyKho_Integration_Demo","manager","APPROVED",1,2),
            new SourceCase("source-completed-hidden","true","QuanLyKho_Integration_Lots_Ui","manager","COMPLETED",1,2),
            new SourceCase("source-same-warehouse-visible","true","QuanLyKho_Integration_Lots_Ui","manager","APPROVED",1,1),
            new SourceCase("source-one-warehouse-only","true","QuanLyKho_Integration_Lots_Ui","source-one-warehouse","APPROVED",1,2),
            new SourceCase("source-missing-feature",null,"QuanLyKho_Integration_Lots_Ui","manager","APPROVED",1,2)})
        {
            bool postingClaim=c.User is "manager" or "source-exporter" or "source-post-only";
            bool plannerScope=(c.User=="planner"&&c.From!=c.To)
                ||(c.User=="source-move-planner"&&c.From==c.To);
            bool visible=c.Flag=="true"&&c.Catalog.StartsWith("QuanLyKho_Integration_Lots_",StringComparison.Ordinal)&&c.State=="APPROVED"
                &&(postingClaim||plannerScope);
            await using var factory=SourceFactory(c);using var client=factory.CreateClient(new(){AllowAutoRedirect=false,BaseAddress=new("https://localhost")});
            client.DefaultRequestHeaders.Add("X-Lot-Ui-Test-User",c.User);
            string large=c.Name=="source-same-warehouse-large-quantity"?"&large=true":string.Empty;
            using var response=await client.GetAsync($"/lot-receive-ui-fixture?state={c.State}&from={c.From}&to={c.To}&sourceFlag={c.Flag}{large}");
            string html=await response.Content.ReadAsStringAsync();
            if(c.User=="source-no-read")
            {
                Assert(response.StatusCode==HttpStatusCode.Forbidden,"Application warehouse-read policy must stop the source fixture before rendering.");
                using(var scope=factory.Services.CreateScope())Assert(scope.ServiceProvider.GetRequiredService<WarehouseDbContext>().Database.GetDbConnection().State==System.Data.ConnectionState.Closed,"No-read route opened SQL.");
                string deniedPath=Path.Combine(sourceFolder,c.Name+".html");await File.WriteAllTextAsync(deniedPath,html);sourceArtifacts.Add(new{c.Name,Visible=false,Status=403,Path=deniedPath});sourcePassed++;Console.WriteLine($"PASS LOT-SOURCE-RAZOR-{sourcePassed:D2} {c.Name}-blocked-by-route-policy");continue;
            }
            Assert(response.StatusCode==HttpStatusCode.OK,$"Source Razor fixture failed {c.Name}: {(int)response.StatusCode} {html[..Math.Min(600,html.Length)]}");
            Assert(html.Contains("data-lot-source ")==visible,$"Source panel eligibility mismatch {c.Name}");
            Assert(html.Contains("/js/lot-source.js")==visible&&html.Contains("/css/lot-source.css")==visible,$"Source assets eligibility mismatch {c.Name}");
            Assert(html.Contains("data-transfer-line=\"100\""),"Existing native transfer detail disappeared.");
            bool nativePostPermission=c.State=="APPROVED"&&(c.User is "manager" or "source-exporter" or "source-post-only" or "source-admin-invalid");
            Assert(html.Contains("data-native-transfer-source") == nativePostPermission,"Native posting form does not match current posting permissions.");
            if(visible)
            {
                Assert(html.Contains("data-api=\"/Transfers/7/Lots/Source\"")&&html.Contains("data-source-labels")&&html.Contains("data-source-error role=\"alert\" tabindex=\"-1\""),"Source client/accessibility contract missing.");
                Assert(html.Contains($"data-mode=\"{(c.From==c.To?"M":"S")}\""),"Source mode mismatch.");
                bool mayPost=c.User is "manager" or "source-exporter" or "source-post-only";
                Assert(html.Contains($"data-can-post=\"{mayPost.ToString().ToLowerInvariant()}\""),"Draft and posting permissions were conflated.");
            }
            using(var scope=factory.Services.CreateScope())Assert(scope.ServiceProvider.GetRequiredService<WarehouseDbContext>().Database.GetDbConnection().State==System.Data.ConnectionState.Closed,"Source feature gate opened SQL.");
            string path=Path.Combine(sourceFolder,c.Name+".html");await File.WriteAllTextAsync(path,html);sourceArtifacts.Add(new{c.Name,Visible=visible,Path=path});sourcePassed++;Console.WriteLine($"PASS LOT-SOURCE-RAZOR-{sourcePassed:D2} {c.Name}");
        }
        await File.WriteAllTextAsync(Path.Combine(folder,"render-results.json"),JsonSerializer.Serialize(new{Passed=passed,Artifacts=artifacts,SqlExecuted=false,RealNativeControllerQueryExecuted=false,DatabaseMembershipVerified=false},new JsonSerializerOptions{WriteIndented=true}));
        await File.WriteAllTextAsync(Path.Combine(sourceFolder,"render-results.json"),JsonSerializer.Serialize(new{Passed=sourcePassed,Artifacts=sourceArtifacts,SqlExecuted=false,RealNativeControllerQueryExecuted=false,DatabaseMembershipVerified=false},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"LOT-RECEIVE-RAZOR-COMPLETE {passed}/{passed}. Real compiled native view/layout with synthetic model and test authentication; no SQL/controller-query/browser acceptance.");
        Console.WriteLine($"LOT-SOURCE-RAZOR-COMPLETE {sourcePassed}/{sourcePassed}. Real compiled native view/layout with synthetic model and test authentication; no SQL/controller-query/browser acceptance.");
        return 0;
    }
    private sealed record Case(string Name,string? Flag,string Catalog,string User,string State,bool Same,bool Visible);
    private sealed record SourceCase(string Name,string? Flag,string Catalog,string User,string State,int From,int To);
    private static WebApplicationFactory<global::Program> Factory(Case c)=>new WebApplicationFactory<global::Program>().WithWebHostBuilder(host=>{
        string connection=new SqlConnectionStringBuilder{DataSource="127.0.0.1,1",InitialCatalog=c.Catalog,IntegratedSecurity=true,TrustServerCertificate=true,ConnectTimeout=1}.ConnectionString;
        host.UseEnvironment("Development");host.UseContentRoot(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../..")));
        host.ConfigureAppConfiguration((_,builder)=>builder.AddInMemoryCollection(new Dictionary<string,string?>{["ConnectionStrings:DefaultConnection"]=connection,[TransferLotReceiveHttpGate.ConfigurationKey]=c.Flag}));
        host.ConfigureTestServices(services=>{
            services.RemoveAll<WarehouseDbContext>();services.AddScoped(_=>new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options));
            services.AddDataProtection().UseEphemeralDataProtectionProvider();services.Configure<KeyManagementOptions>(o=>o.XmlRepository=new MemoryKeys());
            services.AddControllersWithViews().AddApplicationPart(typeof(LotReceiveUiFixtureController).Assembly);
            services.AddAuthentication(o=>{o.DefaultAuthenticateScheme="LotUiFixture";o.DefaultChallengeScheme="LotUiFixture";o.DefaultForbidScheme="LotUiFixture";}).AddScheme<AuthenticationSchemeOptions,UiAuthentication>("LotUiFixture",_=>{});
            services.AddLogging(b=>b.ClearProviders());
        });
    });
    private static WebApplicationFactory<global::Program> SourceFactory(SourceCase c)=>new WebApplicationFactory<global::Program>().WithWebHostBuilder(host=>{
        string connection=new SqlConnectionStringBuilder{DataSource="127.0.0.1,1",InitialCatalog=c.Catalog,IntegratedSecurity=true,TrustServerCertificate=true,ConnectTimeout=1}.ConnectionString;
        host.UseEnvironment("Development");host.UseContentRoot(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../..")));
        host.ConfigureAppConfiguration((_,cfg)=>cfg.AddInMemoryCollection(new Dictionary<string,string?>{["ConnectionStrings:DefaultConnection"]=connection,[TransferLotSourceHttpGate.ConfigurationKey]=c.Flag}));
        host.ConfigureTestServices(services=>{
            services.RemoveAll<WarehouseDbContext>();services.AddScoped(_=>new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options));
            services.AddDataProtection().UseEphemeralDataProtectionProvider();services.Configure<KeyManagementOptions>(o=>o.XmlRepository=new MemoryKeys());
            services.AddControllersWithViews().AddApplicationPart(typeof(LotReceiveUiFixtureController).Assembly);
            services.AddAuthentication(o=>{o.DefaultAuthenticateScheme="LotUiFixture";o.DefaultChallengeScheme="LotUiFixture";o.DefaultForbidScheme="LotUiFixture";}).AddScheme<AuthenticationSchemeOptions,UiAuthentication>("LotUiFixture",_=>{});
            services.AddLogging(b=>b.ClearProviders());
        });
    });
    private sealed class MemoryKeys:IXmlRepository
    {
        private readonly List<XElement> elements=[];
        public IReadOnlyCollection<XElement> GetAllElements(){lock(elements)return elements.Select(x=>new XElement(x)).ToArray();}
        public void StoreElement(XElement element,string friendlyName){lock(elements)elements.Add(new XElement(element));}
    }
    private sealed class UiAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            string mode=Request.Headers["X-Lot-Ui-Test-User"].ToString();if(string.IsNullOrEmpty(mode))return Task.FromResult(AuthenticateResult.NoResult());
            var claims=new List<Claim>{new(ClaimTypes.NameIdentifier,"8"),new(ClaimTypes.Name,"lot-ui-synthetic"),new(Access.PermissionClaim,Access.WarehouseRead),new(Access.EmployeeClaim,mode is "invalid" or "admin-invalid"?"0":"8")};
            if(mode!="reader")claims.Add(new(Access.PermissionClaim,Access.Receive));
            if(mode is not ("source-only" or "source-one-warehouse" or "source-move-planner"))claims.Add(new(Access.WarehouseClaim,"2"));
            if(mode is "manager" or "source-only" or "source-one-warehouse" or "source-move-planner" or "source-post-only")claims.Add(new(Access.WarehouseClaim,"1"));
            if(mode=="manager")claims.Add(new(Access.PermissionClaim,Access.PostTransfer));
            if(mode=="admin-invalid")claims.Add(new(ClaimTypes.Role,Access.Admin));
            if(mode=="planner")claims.Add(new(Access.PermissionClaim,Access.Transfer));
            if(mode=="source-exporter")claims.Add(new(Access.PermissionClaim,Access.Export));
            if(mode=="source-post-only")claims.Add(new(Access.PermissionClaim,Access.PostTransfer));
            if(mode=="source-move-planner")claims.Add(new(Access.PermissionClaim,Access.Transfer));
            if(mode=="source-receive-only")claims.Add(new(Access.PermissionClaim,Access.Receive));
            if(mode=="source-no-read"){claims.RemoveAll(x=>x.Type==Access.PermissionClaim&&x.Value==Access.WarehouseRead);claims.Add(new(Access.PermissionClaim,Access.Transfer));}
            if(mode is "source-invalid" or "source-admin-invalid")claims.RemoveAll(x=>x.Type==Access.EmployeeClaim);
            if(mode=="source-admin-invalid")claims.Add(new(ClaimTypes.Role,Access.Admin));
            if(mode=="source-one-warehouse")claims.Add(new(Access.PermissionClaim,Access.Transfer));
            if(mode is "planner" or "source-exporter")claims.Add(new(Access.WarehouseClaim,"1"));
            return Task.FromResult(AuthenticateResult.Success(new(new(new ClaimsIdentity(claims,Scheme.Name)),Scheme.Name)));
        }
    }
}

// This controller exists only in the test assembly; the web project excludes tests/**/*.cs.
[Authorize(Policy=Access.WarehouseRead),Route("/lot-receive-ui-fixture")]
public sealed class LotReceiveUiFixtureController:Controller
{
    [HttpGet]
    public IActionResult Index(string state="IN_TRANSIT",bool sameWarehouse=false)
    {
        RouteData.Values["controller"]="Transfers";RouteData.Values["action"]="Details";RouteData.Values["id"]=7;
        bool sourceFixture=Request.Query.ContainsKey("sourceFlag");int from=sourceFixture?int.Parse(Request.Query["from"].ToString()):1;int to=sourceFixture?int.Parse(Request.Query["to"].ToString()):sameWarehouse?1:2;
        var transfer=new StockTransfer{TransferId=7,TransferCode=sourceFixture?"UI-LOT-SOURCE":"UI-LOT-RECEIVE",FromWarehouseId=from,ToWarehouseId=to,TransferDate=new(2026,11,30),Status=state,CreatedBy=8};
        decimal trackedQuantity=sourceFixture&&Request.Query.ContainsKey("large")?9007199254740993.01m:10m;
        return View("/Views/Transfers/Details.cshtml",new TransferDetails(transfer,"Kho thử A","Kho thử B",
            [new(100,"QA-LOT · Nước rửa <đặc biệt>","A-01","B-01",trackedQuantity,0,trackedQuantity,0),new(101,"QA-PLAIN · Không theo lô","A-01","B-01",1,0,1,0)],50,Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee"),new(2026,11,29,18,0,0),[]));
    }
}
