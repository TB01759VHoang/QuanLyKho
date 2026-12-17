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

internal static class CustomerReturnLotUiRenderTests
{
    public static async Task<int> RunReportsAsync()
    {
        string folder = Environment.GetEnvironmentVariable("QLK_LOT_REPORT_UI_ARTIFACT_DIR") ?? "";
        if (!Path.IsPathFullyQualified(folder) || (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()))
            throw new ArgumentException("Provide a fresh absolute QLK_LOT_REPORT_UI_ARTIFACT_DIR.");
        Directory.CreateDirectory(folder);
        await using var factory = Factory(new("reports",null,"QuanLyKho_Integration_Lots_ReportUi","reader",false,false));
        using var client = factory.CreateClient(new(){AllowAutoRedirect=false,BaseAddress=new("https://localhost")});
        client.DefaultRequestHeaders.Add("X-Customer-Return-Ui-User","reader");
        int passed = 0;
        foreach (string surface in new[]{"LotExpiry","LotCard","Turnover"})
        foreach (bool empty in new[]{false,true})
        {
            using var response = await client.GetAsync($"/lot-report-ui-fixture?surface={surface}&empty={empty}");
            string html = await response.Content.ReadAsStringAsync();
            await File.WriteAllTextAsync(Path.Combine(folder,$"{surface}-{empty}.html"),html);
            if(response.StatusCode!=HttpStatusCode.OK || !html.Contains("<table") || !html.Contains("method=\"get\""))
                throw new Exception($"Report Razor failed: {surface}/{empty}: {html}");
            if(!empty && (!html.Contains("&lt;script&gt;") || html.Contains("<script>unsafe"))) throw new Exception("Report data is not encoded.");
            if(surface=="LotExpiry" && !empty && (!html.Contains("selected=\"selected\"")
                || !html.Contains("locationId=3") || !html.Contains("productId=5") || !html.Contains("lotId=9")))
                throw new Exception("Report selection or card link lost its scope.");
            Console.WriteLine($"PASS LOT-REPORT-RAZOR-{++passed:D2} {surface}/{empty}");
        }
        foreach(string route in new[]{"/Inventory/LotExpiry?warehouseId=7", "/Inventory/LotCard?warehouseId=7&locationId=3&productId=5&lotId=9"})
        {
            using var response=await client.GetAsync(route);
            if(response.StatusCode!=HttpStatusCode.Forbidden) throw new Exception("Real report route did not block an unassigned warehouse: "+response.StatusCode);
            Console.WriteLine($"PASS LOT-REPORT-RAZOR-{++passed:D2} actual-controller-warehouse-forbidden {route}");
        }
        client.DefaultRequestHeaders.Remove("X-Customer-Return-Ui-User");
        using(var response=await client.GetAsync("/Inventory/Turnover"))
        {
            if(response.StatusCode!=HttpStatusCode.Unauthorized) throw new Exception("Anonymous report request was accepted.");
            Console.WriteLine($"PASS LOT-REPORT-RAZOR-{++passed:D2} anonymous-report-unauthorized");
        }
        using var scope=factory.Services.CreateScope();
        if(scope.ServiceProvider.GetRequiredService<WarehouseDbContext>().Database.GetDbConnection().State!=System.Data.ConnectionState.Closed)
            throw new Exception("Report fixture opened SQL.");
        Console.WriteLine($"Lot report Razor/HTTP: {passed}/9. Six synthetic view models and three actual route authorization checks; no live SQL or browser.");
        return 0;
    }

    public static async Task<int> RunAsync()
    {
        string? folder=Environment.GetEnvironmentVariable("QLK_LOT_CUSTOMER_RETURN_UI_ARTIFACT_DIR");
        if(string.IsNullOrWhiteSpace(folder)||!Path.IsPathFullyQualified(folder))
        {Console.Error.WriteLine("Provide an absolute empty QLK_LOT_CUSTOMER_RETURN_UI_ARTIFACT_DIR. No SQL sent.");return 2;}
        folder=Path.GetFullPath(folder);
        if(Directory.Exists(folder)&&Directory.EnumerateFileSystemEntries(folder).Any())throw new InvalidOperationException("Keep existing UI artifacts; choose a fresh output directory.");
        Directory.CreateDirectory(folder);
        int passed=0;var artifacts=new List<object>();
        void Assert(bool value,string message){if(!value)throw new Exception(message);}
        void Pass(string name){Console.WriteLine($"PASS LOT-CUSTOMER-RETURN-RAZOR-{++passed:D2} {name}");}
        var cases=new[]{
            new Case("enabled","true","QuanLyKho_Integration_Lots_ReturnUi","writer",true,false),
            new Case("stale-draft","true","QuanLyKho_Integration_Lots_ReturnUi","writer",true,true),
            new Case("missing-feature",null,"QuanLyKho_Integration_Lots_ReturnUi","writer",false,false),
            new Case("demo-catalog","true","QuanLyKho_Integration_Demo","writer",false,false),
            new Case("read-only","true","QuanLyKho_Integration_Lots_ReturnUi","reader",false,false),
            new Case("invalid-employee","true","QuanLyKho_Integration_Lots_ReturnUi","invalid",false,false)
        };
        foreach(var c in cases)
        {
            await using var factory=Factory(c);
            using var client=factory.CreateClient(new(){AllowAutoRedirect=false,BaseAddress=new("https://localhost")});
            client.DefaultRequestHeaders.Add("X-Customer-Return-Ui-User",c.User);
            using var response=await client.GetAsync($"/customer-return-ui-fixture?stale={c.Stale.ToString().ToLowerInvariant()}");
            string html=await response.Content.ReadAsStringAsync();
            await File.WriteAllTextAsync(Path.Combine(folder,c.Name+".html"),html);
            Assert(response.StatusCode==HttpStatusCode.OK,$"Return Razor fixture failed {c.Name}: {(int)response.StatusCode} {html[..Math.Min(html.Length,600)]}");
            Assert(html.Contains("Phân bổ hàng khách trả theo lô")==c.Visible,$"Return UI gate mismatch {c.Name}.");
            Assert(html.Contains("SaveCustomerLotDraft")==c.Visible,$"Save endpoint visibility mismatch {c.Name}.");
            if(c.Visible)
            {
                Assert(html.Contains("name=\"__RequestVerificationToken\""),"Antiforgery token is missing from the draft form.");
                Assert(html.Contains("name=\"RequestId\"")&&html.Contains("name=\"ExpectedRevision\" value=\"3\"")
                    &&html.Contains("name=\"ExpectedSourceVersion\" value=\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\""),"Draft concurrency fields are missing.");
                foreach(int index in new[]{0,1,2})Assert(html.Contains($"name=\"Lines[{index}].ReturnDetailId\""),$"Allocation row {index} was not bound independently.");
                string[] quantityInputs=System.Text.RegularExpressions.Regex.Matches(html,"<input[^>]*name=\"Lines\\[[0-9]+\\]\\.Quantity\"[^>]*>")
                    .Select(match=>match.Value).ToArray();
                Assert(quantityInputs.Any(input=>input.Contains("name=\"Lines[0].Quantity\"")&&input.Contains("value=\"1.25\""))
                    &&quantityInputs.Any(input=>input.Contains("name=\"Lines[1].Quantity\"")&&input.Contains("value=\"0\""))
                    &&quantityInputs.Any(input=>input.Contains("name=\"Lines[2].Quantity\"")&&input.Contains("value=\"0\"")),
                    "Saved allocation quantities or later empty rows are not rendered correctly: "+string.Join(" | ",quantityInputs));
                Assert(html.Contains("&lt;h&#xE0;ng d&#x1EC5; v&#x1EE1;&gt;")&&!html.Contains("<hàng dễ vỡ>")&&!html.Contains("rowIndex++"),
                    "Razor did not encode source data safely or emitted a literal row counter.");
                Assert(html.Contains("HSD 2027-01-15")&&html.Contains("Lưu phân bổ lô")&&html.Contains("chưa ghi sổ"),"Lot detail, save control or draft-only explanation is missing.");
                Assert(html.Contains("Nguồn hoặc dòng trả đã thay đổi")==c.Stale,"Stale source warning mismatch.");
            }
            using(var scope=factory.Services.CreateScope())
                Assert(scope.ServiceProvider.GetRequiredService<WarehouseDbContext>().Database.GetDbConnection().State==System.Data.ConnectionState.Closed,"Razor render opened SQL.");
            string path=Path.Combine(folder,c.Name+".html");await File.WriteAllTextAsync(path,html);artifacts.Add(new{c.Name,c.Visible,c.Stale,Path=path});Pass(c.Name);

            using var supplierResponse=await client.GetAsync($"/supplier-return-ui-fixture?stale={c.Stale.ToString().ToLowerInvariant()}");
            string supplierHtml=await supplierResponse.Content.ReadAsStringAsync();
            Assert(supplierResponse.StatusCode==HttpStatusCode.OK,$"Supplier return Razor fixture failed {c.Name}: {(int)supplierResponse.StatusCode} {supplierHtml[..Math.Min(supplierHtml.Length,600)]}");
            Assert(supplierHtml.Contains("Phân bổ hàng trả nhà cung cấp theo lô")==c.Visible,$"Supplier return UI gate mismatch {c.Name}.");
            Assert(supplierHtml.Contains("SaveSupplierLotDraft")==c.Visible,$"Supplier return save endpoint visibility mismatch {c.Name}.");
            if(c.Visible)
            {
                Assert(supplierHtml.Contains("name=\"__RequestVerificationToken\""),"Supplier return antiforgery token is missing.");
                Assert(supplierHtml.Contains("name=\"ExpectedRevision\" value=\"3\"")
                    &&supplierHtml.Contains("name=\"ExpectedPolicyVersion\" value=\"CCCCCCCCCCCCCCCC\"")
                    &&supplierHtml.Contains("name=\"ExpectedWarehouseDate\" value=\"2026-12-02\""),"Supplier return concurrency or policy fields are missing.");
                foreach(int index in new[]{0,1})Assert(supplierHtml.Contains($"name=\"Lines[{index}].PurchaseReturnDetailId\""),$"Supplier allocation row {index} was not bound independently.");
                Assert(supplierHtml.Contains("value=\"0.5\"")&&supplierHtml.Contains("LOT-SUP-A")
                    &&supplierHtml.Contains("HSD 2027-01-15")&&supplierHtml.Contains("Lưu phân bổ trả NCC"),
                    "Saved supplier allocation, original lot details or draft-only action is missing.");
                Assert(supplierHtml.Contains("Nguồn nhập, chính sách kho, ngày kho hoặc số dư lô đã đổi")==c.Stale,
                    "Supplier stale snapshot warning mismatch.");
            }
            string supplierPath=Path.Combine(folder,c.Name+"-supplier.html");await File.WriteAllTextAsync(supplierPath,supplierHtml);
            artifacts.Add(new{c.Name,Surface="supplier",c.Visible,c.Stale,Path=supplierPath});
            Pass(c.Name+"-supplier");
        }
        await File.WriteAllTextAsync(Path.Combine(folder,"render-results.json"),JsonSerializer.Serialize(new{Passed=passed,Expected=12,Artifacts=artifacts,SqlExecuted=false,RealNativeControllerQueryExecuted=false,DatabaseMembershipVerified=false,BrowserExecution=false},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"LOT-RETURN-RAZOR-COMPLETE {passed}/12 customer/supplier Razor and feature-gate checks. Synthetic preview data only; no SQL, native-controller query, browser or database-authorization acceptance.");
        return 0;
    }

    private sealed record Case(string Name,string? Flag,string Catalog,string User,bool Visible,bool Stale);

    private static WebApplicationFactory<global::Program> Factory(Case c)=>new WebApplicationFactory<global::Program>().WithWebHostBuilder(host=>{
        string connection=new SqlConnectionStringBuilder{DataSource="127.0.0.1,1",InitialCatalog=c.Catalog,IntegratedSecurity=true,TrustServerCertificate=true,ConnectTimeout=1}.ConnectionString;
        host.UseEnvironment("Development");host.UseContentRoot(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../..")));
        host.ConfigureAppConfiguration((_,builder)=>builder.AddInMemoryCollection(new Dictionary<string,string?>{
            ["ConnectionStrings:DefaultConnection"]=connection,[ReturnLotHttpGate.ConfigurationKey]=c.Flag}));
        host.ConfigureTestServices(services=>{
            services.RemoveAll<WarehouseDbContext>();services.AddScoped(_=>new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options));
            services.AddDataProtection().UseEphemeralDataProtectionProvider();services.Configure<KeyManagementOptions>(o=>o.XmlRepository=new MemoryKeys());
            services.AddControllersWithViews().AddApplicationPart(typeof(CustomerReturnLotUiFixtureController).Assembly);
            services.AddAuthentication(o=>{o.DefaultAuthenticateScheme="CustomerReturnUi";o.DefaultChallengeScheme="CustomerReturnUi";o.DefaultForbidScheme="CustomerReturnUi";})
                .AddScheme<AuthenticationSchemeOptions,UiAuthentication>("CustomerReturnUi",_=>{});
            services.AddLogging(b=>b.ClearProviders());
        });
    });

    private sealed class MemoryKeys:IXmlRepository
    {
        private readonly List<XElement> elements=[];
        public IReadOnlyCollection<XElement> GetAllElements(){lock(elements)return elements.Select(x=>new XElement(x)).ToArray();}
        public void StoreElement(XElement element,string friendlyName){lock(elements)elements.Add(new XElement(element));}
    }

    private sealed class UiAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder)
        :AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            string mode=Request.Headers["X-Customer-Return-Ui-User"].ToString();
            if(string.IsNullOrEmpty(mode))return Task.FromResult(AuthenticateResult.NoResult());
            var claims=new List<Claim>{new(ClaimTypes.NameIdentifier,"8"),new(ClaimTypes.Name,"return-ui-synthetic"),
                new(Access.PermissionClaim,Access.WarehouseRead)};
            if(mode!="reader")claims.Add(new(Access.PermissionClaim,Access.ReturnWrite));
            if(mode!="invalid")claims.Add(new(Access.EmployeeClaim,"8"));
            return Task.FromResult(AuthenticateResult.Success(new(new(new ClaimsIdentity(claims,Scheme.Name)),Scheme.Name)));
        }
    }
}

[Authorize(Policy=Access.WarehouseRead),Route("/lot-report-ui-fixture")]
public sealed class LotReportUiFixtureController:Controller
{
    [HttpGet]
    public IActionResult Index(string surface,bool empty=false)
    {
        RouteData.Values["controller"]="Inventory";RouteData.Values["action"]=surface;
        return surface switch
        {
            "LotExpiry" => View("/Views/Inventory/LotExpiry.cshtml",new LotExpiryList(7,30,"<script>unsafe",
                empty?[]:[new(7,"W","A","SKU","<script>unsafe",9,"LOT",2,new(2026,12,5),3,false)
                    {LocationId=3,ProductId=5,WarehouseDate=new(2026,12,2)}],
                [new("Kho 7","7"),new("Kho 8","8")],null)),
            "LotCard" => View("/Views/Inventory/LotCard.cshtml",new LotCardList(7,3,5,9,null,null,
                empty?[]:[new(1,"IMPORT",new(2026,12,2),2,2,"<script>unsafe")],null)),
            "Turnover" => View("/Views/Inventory/Turnover.cshtml",new LotTurnoverList(new(2026,11,1),new(2026,11,30),null,
                empty?[]:[new(5,"SKU","<script>unsafe",4,8,.5m,30)],null)),
            _=>BadRequest()
        };
    }
}

[Authorize(Policy=Access.WarehouseRead),Route("/customer-return-ui-fixture")]
public sealed class CustomerReturnLotUiFixtureController:Controller
{
    [HttpGet]
    public IActionResult Index(bool stale=false)
    {
        RouteData.Values["controller"]="Returns";RouteData.Values["action"]="Details";RouteData.Values["kind"]="customer";RouteData.Values["id"]=42;
        var origins=new CustomerReturnLotOrigin[]{
            new(91,20,301,2,5,701,10m,2m,"LOT-2027-A",new(2026,1,1),new(2027,1,15)),
            new(91,20,301,2,5,702,5m,0m,"LOT-2027-B",new(2026,2,1),new(2027,2,15)),
            new(91,20,302,2,6,703,8m,1m,"LOT-2027-C",new(2026,3,1),new(2027,3,15))};
        var sources=new CustomerReturnLotSource[]{
            new(501,2,20,301,5,1001,1.25m,"GOOD","P-005 · <hàng dễ vỡ>"),
            new(502,2,20,302,6,1002,.75m,"DAMAGED","P-006 · Hàng hỏng")};
        var page=new CustomerReturnLotDraftPage(new string('A',64),3,stale?new string('B',64):new string('A',64),
            [new(501,91,701,1.25m)],sources,origins);
        var model=new ReturnDetailsModel("customer",42,"SR-QA-0042",2,"Kho thử",20,"APPROVED","Kiểm tra lô",[],null,Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee"))
        {ShowCustomerLotDraft=HttpContext.RequestServices.GetRequiredService<ReturnLotHttpGate>().AllowsDraft(User),CustomerLotDraft=page};
        return View("/Views/Returns/Details.cshtml",model);
    }
}

[Authorize(Policy=Access.WarehouseRead),Route("/supplier-return-ui-fixture")]
public sealed class SupplierReturnLotUiFixtureController:Controller
{
    [HttpGet]
    public IActionResult Index(bool stale=false)
    {
        RouteData.Values["controller"]="Returns";RouteData.Values["action"]="Details";RouteData.Values["kind"]="supplier";RouteData.Values["id"]=43;
        var origins=new SupplierReturnLotOrigin[]{
            new(191,30,401,2,5,701,1001,1002,6,2,0,"LOT-SUP-A",new(2026,1,1),new(2027,1,15)),
            new(191,30,401,2,5,702,1001,1002,2,0,0,"LOT-SUP-B",new(2026,2,1),new(2027,2,15))};
        var sources=new SupplierReturnLotSource[]{new(601,2,30,401,5,1002,1m)};
        var receipt=new SupplierReturnLotReceipt(191,30,401,2,5,1001,1002,10m,8m,2m);
        var balances=new SupplierReturnLotBalance[]{
            new(new(701,2,1002,5,5m,new(2027,1,15),true,true,true,"LOT-SUP-A",new(2026,1,1)),"0000000000000001",new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero)),
            new(new(702,2,1002,5,4m,new(2027,2,15),true,true,true,"LOT-SUP-B",new(2026,2,1)),"0000000000000002",new DateTimeOffset(2026,2,1,0,0,0,TimeSpan.Zero))};
        var page=new SupplierReturnLotDraftPage(new string('A',64),new string('C',16),3,
            stale?new string('B',64):new string('A',64),new string('C',16),new(2026,12,2),new(2026,12,2),
            [new(601,191,701,.5m,"0000000000000001")],sources,[receipt],origins,balances,new Dictionary<int,decimal>{{5,8m}});
        var model=new ReturnDetailsModel("supplier",43,"PR-QA-0043",2,"Kho thử",30,"APPROVED","Kiểm tra lô",[],null,
            Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee"))
        {ShowSupplierLotDraft=HttpContext.RequestServices.GetRequiredService<ReturnLotHttpGate>().AllowsDraft(User),SupplierLotDraft=page};
        return View("/Views/Returns/Details.cshtml",model);
    }
}
