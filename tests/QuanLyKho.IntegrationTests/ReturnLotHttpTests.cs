using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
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
using Microsoft.Net.Http.Headers;
using QuanLyKho.Data;

namespace QuanLyKho.IntegrationTests;

/// <summary>Real HTTP boundary checks against the isolated draft databases after SQL adapter suites.</summary>
internal static partial class ReturnLotHttpTests
{
    private sealed record Source(int ReturnId,int DetailId,int WarehouseId,int EmployeeId);

    public static async Task<int> RunReportHttpAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if(string.IsNullOrWhiteSpace(connection)||!new SqlConnectionStringBuilder(connection).InitialCatalog
            .StartsWith("QuanLyKho_Integration_Lots_",StringComparison.Ordinal))
        {Console.Error.WriteLine("Use an isolated lot integration catalog. No HTTP or SQL sent.");return 2;}
        var link=await ReadLotLinkAsync(connection);
        await using var factory=Factory(connection,"false","admin",8);
        using var http=factory.CreateClient(new(){BaseAddress=new("https://localhost")});
        var expiry=await http.GetAsync("/Inventory/LotExpiry?days=3660");
        if(expiry.StatusCode!=HttpStatusCode.OK)throw new Exception($"Expiry report returned {(int)expiry.StatusCode}.");
        string expiryHtml=await expiry.Content.ReadAsStringAsync();
        if(!expiryHtml.Contains("Lô sắp hết hạn",StringComparison.OrdinalIgnoreCase))
            throw new Exception("Expiry report heading did not render.");
        Save("report-expiry.html",expiryHtml);Console.WriteLine("PASS LOT-REPORT-HTTP-01 expiry-report-renders-from-real-SQL");

        var card=await http.GetAsync($"/Inventory/LotCard?warehouseId={link.WarehouseId}&locationId={link.LocationId}&productId={link.ProductId}&lotId={link.LotId}&from=2000-01-01&to=2100-01-01");
        if(card.StatusCode!=HttpStatusCode.OK)throw new Exception($"Lot card returned {(int)card.StatusCode}.");
        string cardHtml=await card.Content.ReadAsStringAsync();
        Save("report-lot-card.html",cardHtml);
        if(!cardHtml.Contains("Tồn đầu kỳ",StringComparison.OrdinalIgnoreCase)||!cardHtml.Contains("Tồn cuối kỳ",StringComparison.OrdinalIgnoreCase))
            throw new Exception("Lot card opening/closing balances did not render.");
        Console.WriteLine("PASS LOT-REPORT-HTTP-02 historical-lot-card-renders-opening-and-closing");

        var turnover=await http.GetAsync("/Inventory/Turnover?from=2000-01-01&to=2100-01-01");
        if(turnover.StatusCode!=HttpStatusCode.OK)throw new Exception($"Turnover report returned {(int)turnover.StatusCode}.");
        string turnoverHtml=await turnover.Content.ReadAsStringAsync();
        if(!turnoverHtml.Contains("Vòng quay",StringComparison.OrdinalIgnoreCase))throw new Exception("Turnover heading did not render.");
        Save("report-turnover.html",turnoverHtml);Console.WriteLine("PASS LOT-REPORT-HTTP-03 turnover-report-renders-from-real-SQL");
        Console.WriteLine("LOT-REPORT-HTTP-COMPLETE 3/3 real HTTP/SQL report checks; reads only.");return 0;

        void Save(string name,string html)
        {string? directory=Environment.GetEnvironmentVariable("QLK_LOT_REPORT_HTTP_ARTIFACT_DIR");if(!string.IsNullOrWhiteSpace(directory))File.WriteAllText(Path.Combine(directory,name),html);}
    }

    private sealed record LotLink(int WarehouseId,int LocationId,int ProductId,int LotId);
    private static async Task<LotLink> ReadLotLinkAsync(string connection)
    {
        await using var sql=new SqlConnection(connection);await sql.OpenAsync();await using var command=sql.CreateCommand();
        command.CommandText="""
            SELECT TOP(1) b.WarehouseId,b.LocationId,b.ProductId,b.LotId FROM dbo.StockLotBalances b
                WHERE b.Quantity>0 AND EXISTS(SELECT 1 FROM dbo.LotStockHistory h WHERE h.WarehouseId=b.WarehouseId
                    AND h.LocationId=b.LocationId AND h.ProductId=b.ProductId AND h.LotId=b.LotId)
            UNION ALL
            SELECT TOP(1) h.WarehouseId,h.LocationId,h.ProductId,h.LotId FROM dbo.LotStockHistory h
                WHERE NOT EXISTS(SELECT 1 FROM dbo.StockLotBalances b WHERE b.WarehouseId=h.WarehouseId
                    AND b.LocationId=h.LocationId AND b.ProductId=h.ProductId AND b.LotId=h.LotId AND b.Quantity>0)
            """;
        await using var reader=await command.ExecuteReaderAsync();if(!await reader.ReadAsync())throw new Exception("No positive lot/history fixture supports the card route.");
        return new(reader.GetInt32(0),reader.GetInt32(1),reader.GetInt32(2),reader.GetInt32(3));
    }

    public static async Task<int> RunAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        string kind=Environment.GetEnvironmentVariable("QLK_LOT_RETURN_HTTP_KIND")?.Trim().ToLowerInvariant()??"";
        if(string.IsNullOrWhiteSpace(connection)||kind is not("customer" or "supplier"))
        {Console.Error.WriteLine("Provide an isolated connection and QLK_LOT_RETURN_HTTP_KIND=customer|supplier. No HTTP or SQL sent.");return 2;}
        var builder=new SqlConnectionStringBuilder(connection);
        string expectedPrefix=kind=="customer"?"QuanLyKho_Integration_Lots_CustomerDraft_":"QuanLyKho_Integration_Lots_SupplierDraft_";
        if(!builder.InitialCatalog.StartsWith(expectedPrefix,StringComparison.Ordinal))
        {Console.Error.WriteLine("Return HTTP test requires the matching isolated CustomerDraft or SupplierDraft catalog. No request sent.");return 2;}
        if(kind=="supplier"&&Environment.GetEnvironmentVariable("QLK_SEED_SUPPLIER_HTTP_COPY")=="1")
            await LotSupplierReturnDraftSqlTests.SeedHttpCopyAsync(connection);
        var source=await ReadSourceAsync(connection,kind);
        await using var activation=await ReturnHttpActivation.CreateAsync(connection,kind,source.ReturnId);
        int beforeHeaders=await CountDraftsAsync(connection,kind,source.ReturnId);
        int passed=0;
        void Assert(bool value,string message){if(!value)throw new Exception(message);}
        void Pass(string name){Console.WriteLine($"PASS LOT-RETURN-HTTP-{kind.ToUpperInvariant()}-{++passed:D2} {name}");}

        await using(var disabled=Factory(connection,"false", "admin"))
        using(var client=disabled.CreateClient(new(){AllowAutoRedirect=false,BaseAddress=new("https://localhost")}))
        {
            using var page=await client.GetAsync($"/Returns/Details?kind={kind}&id={source.ReturnId}");
            string token=Match(await page.Content.ReadAsStringAsync(),"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
            using var message=new HttpRequestMessage(HttpMethod.Post,Route(kind,source.ReturnId)){Content=new FormUrlEncodedContent(new Dictionary<string,string>{{"RequestId",Guid.NewGuid().ToString()}})};
            message.Headers.Add("RequestVerificationToken",token);
            using var response=await client.SendAsync(message);
            Assert(response.StatusCode==HttpStatusCode.NotFound,$"Disabled return draft gate must stop before the controller; got {(int)response.StatusCode} {response.ReasonPhrase}.");
            Pass("disabled-gate-is-not-found");
        }
        await using(var unauthorized=Factory(connection,"true", "reader"))
        using(var client=unauthorized.CreateClient(new(){AllowAutoRedirect=false,BaseAddress=new("https://localhost")}))
        {
            using var message=new HttpRequestMessage(HttpMethod.Post,Route(kind,source.ReturnId)){Content=new FormUrlEncodedContent(new Dictionary<string,string>{{"RequestId",Guid.NewGuid().ToString()}})};
            using var response=await client.SendAsync(message);
            Assert(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden,$"A reader without RETURN_WRITE must not reach the controller; got {(int)response.StatusCode} {response.ReasonPhrase}.");
            Pass("missing-return-write-is-blocked-before-controller");
        }

        await using var factory=Factory(connection,"true", "admin",source.EmployeeId);
        using var http=factory.CreateClient(new(){AllowAutoRedirect=false,BaseAddress=new("https://localhost")});
        using var get=await http.GetAsync($"/Returns/Details?kind={kind}&id={source.ReturnId}");
        string html=await get.Content.ReadAsStringAsync();
        string? artifactDir=Environment.GetEnvironmentVariable("QLK_LOT_RETURN_HTTP_ARTIFACT_DIR");
        if(!string.IsNullOrWhiteSpace(artifactDir))await File.WriteAllTextAsync(Path.Combine(artifactDir,$"{kind}-details.html"),html);
        Assert(get.StatusCode==HttpStatusCode.OK,"Real return details page must render through the enabled HTTP boundary.");
        string action=$"/Returns/Save{(kind=="customer"?"Customer":"Supplier")}LotDraft/{source.ReturnId}";
        Assert(Regex.IsMatch(html,$"<form\\b[^>]*\\baction=\"{Regex.Escape(action)}\"",RegexOptions.CultureInvariant),
            $"Enabled page did not render the matching draft form action {action}; status={(int)get.StatusCode}.");
        string anti=Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        string revision=Match(html,"name=\"ExpectedRevision\" value=\"([^\"]+)\"");
        string sourceVersion=Match(html,"name=\"ExpectedSourceVersion\" value=\"([^\"]+)\"");
        var values=new Dictionary<string,string>{{"RequestId",Guid.NewGuid().ToString()},{"ExpectedRevision",revision},{"ExpectedSourceVersion",sourceVersion}};
        if(kind=="supplier")
        {
            values["ExpectedPolicyVersion"]=Match(html,"name=\"ExpectedPolicyVersion\" value=\"([^\"]+)\"");
            values["ExpectedWarehouseDate"]=Match(html,"name=\"ExpectedWarehouseDate\" value=\"([^\"]+)\"");
        }
        var rows=ReadRows(html,kind);
        Assert(rows.Count>0,"The real page must bind at least one lot row.");
        if(kind=="customer")Assert(rows.Count>=2,"Customer return must expose both original lots used by the SQL fixture.");
        for(int i=0;i<rows.Count;i++)
        {
            foreach(var pair in rows[i])values[$"Lines[{i}].{pair.Key}"]=pair.Value;
            if(kind=="customer")values[$"Lines[{i}].Quantity"]=i==0?"1.25":"0.75";
            else if(i==0)values[$"Lines[{i}].Quantity"]="1";
            else values[$"Lines[{i}].Quantity"]="0";
        }
        using var tokenMessage=new HttpRequestMessage(HttpMethod.Post,Route(kind,source.ReturnId)){Content=new FormUrlEncodedContent(values)};
        tokenMessage.Headers.Add("RequestVerificationToken",anti);
        using var post=await http.SendAsync(tokenMessage);
        Assert(post.StatusCode==HttpStatusCode.Redirect,"Valid draft form should redirect back to return details.");
        Assert(post.Headers.Location?.ToString().Contains($"kind={kind}",StringComparison.OrdinalIgnoreCase)==true,"Successful draft did not redirect to the matching return kind.");
        Pass("valid-form-reaches-real-service-and-redirects");
        int headers=await CountDraftsAsync(connection,kind,source.ReturnId);
        Assert(headers==beforeHeaders+1,"Successful HTTP save must persist exactly one new real draft header.");
        Pass("valid-http-save-persists-a-real-draft-header");

        using var replayRequest=new HttpRequestMessage(HttpMethod.Post,Route(kind,source.ReturnId)){Content=new FormUrlEncodedContent(values)};
        replayRequest.Headers.Add("RequestVerificationToken",anti);
        using var replay=await http.SendAsync(replayRequest);
        Assert(replay.StatusCode==HttpStatusCode.Redirect && await CountDraftsAsync(connection,kind,source.ReturnId)==headers,
            "Replay must preserve the exact draft count.");
        Pass("http-replay-does-not-create-a-second-draft");

        using var badCsrf=new HttpRequestMessage(HttpMethod.Post,Route(kind,source.ReturnId)){Content=new FormUrlEncodedContent(values)};
        badCsrf.Headers.Add("RequestVerificationToken","invalid");
        using var csrf=await http.SendAsync(badCsrf);
        Assert(csrf.StatusCode==HttpStatusCode.BadRequest,"Invalid antiforgery token must stop before persistence.");
        Pass("invalid-antiforgery-stops-before-persistence");
        Assert(await CountDraftsAsync(connection,kind,source.ReturnId)==headers,"CSRF rejection changed persisted draft count.");
        if(Environment.GetEnvironmentVariable("QLK_LOT_RETURN_NATIVE_POST")=="1")
        {
            var before=await ReadPostingStateAsync(connection,kind,source.ReturnId);
            Assert(before.Postings==0,"Native acceptance requires an unposted return.");
            string postRoute=$"/Returns/Post/{source.ReturnId}?kind={kind}";
            var requestId=Guid.NewGuid().ToString();
            async Task<HttpResponseMessage> NativePost(string token)
            {
                using var request=new HttpRequestMessage(HttpMethod.Post,postRoute)
                    {Content=new FormUrlEncodedContent(new Dictionary<string,string>{{"requestId",requestId}})};
                request.Headers.Add("RequestVerificationToken",token);
                return await http.SendAsync(request);
            }
            using(var rejected=await NativePost("invalid"))
                Assert(rejected.StatusCode==HttpStatusCode.BadRequest && await ReadPostingStateAsync(connection,kind,source.ReturnId)==before,
                    "Invalid posting CSRF must preserve stock and history.");
            Pass("native-post-csrf-preserves-stock-and-history");
            using(var posted=await NativePost(anti))
            {
                string body=await posted.Content.ReadAsStringAsync();
                if(!string.IsNullOrWhiteSpace(artifactDir))await File.WriteAllTextAsync(Path.Combine(artifactDir,$"{kind}-native-post.html"),body);
                Assert(posted.StatusCode==HttpStatusCode.Redirect,$"Native posting failed: HTTP {(int)posted.StatusCode}; inspect saved response.");
            }
            var after=await ReadPostingStateAsync(connection,kind,source.ReturnId);
            decimal delta=kind=="customer"?2m:-1m;
            Assert(after.Postings==1 && after.LotPostings==1 && after.Quantity==before.Quantity+delta
                && after.LotQuantity==before.LotQuantity+delta && after.HistoryQuantity==delta && after.LotHistoryQuantity==delta,
                $"Native post must update aggregate/lot balances and both ledgers atomically. Before={before}; After={after}");
            Pass("native-post-updates-stock-lots-and-both-ledgers-atomically");
            using(var replayed=await NativePost(anti))
                Assert(replayed.StatusCode==HttpStatusCode.Redirect && await ReadPostingStateAsync(connection,kind,source.ReturnId)==after,
                    "Native HTTP replay changed stock or history.");
            Pass("native-post-replay-preserves-stock-and-history");
        }
        Console.WriteLine($"LOT-RETURN-HTTP-{kind.ToUpperInvariant()}-COMPLETE {passed}/{passed} real HTTP/SQL checks; native posting enabled={Environment.GetEnvironmentVariable("QLK_LOT_RETURN_NATIVE_POST")=="1"}.");
        return 0;
    }

    private static string Route(string kind,int id)=>$"/Returns/Save{(kind=="customer"?"Customer":"Supplier")}LotDraft/{id}";

    private static string Match(string html,string pattern)
    {
        var match=Regex.Match(html,pattern,RegexOptions.CultureInvariant);
        if(!match.Success)throw new Exception("Required real return form field was not rendered: "+pattern);
        return match.Groups[1].Value;
    }

    private static List<Dictionary<string,string>> ReadRows(string html,string kind)
    {
        string detail=kind=="customer"?"ReturnDetailId":"PurchaseReturnDetailId";
        var matches=Regex.Matches(html,$"name=\"Lines\\[(\\d+)\\]\\.{detail}\" value=\"([^\"]+)\"",RegexOptions.CultureInvariant);
        var rows=new List<Dictionary<string,string>>();
        foreach(Match match in matches)
        {
            int index=int.Parse(match.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
            while(rows.Count<=index)rows.Add([]);
            rows[index][detail]=match.Groups[2].Value;
            rows[index]["SourcePostingId"]=MatchIndexed(html,index,"SourcePostingId");
            rows[index]["LotId"]=MatchIndexed(html,index,"LotId");
            if(kind=="supplier")rows[index]["ExpectedBalanceVersion"]=MatchIndexed(html,index,"ExpectedBalanceVersion");
        }
        return rows;
    }

    private static string MatchIndexed(string html,int index,string field)=>Match(html,$"name=\"Lines\\[{index}\\]\\.{field}\" value=\"([^\"]*)\"");

    private static async Task<Source> ReadSourceAsync(string connection,string kind)
    {
        await using var sql=new SqlConnection(connection);await sql.OpenAsync();await using var command=sql.CreateCommand();
        command.CommandText=kind=="customer"
            ?"SELECT TOP(1) r.SalesReturnId,d.ReturnDetailId,r.WarehouseId,r.CreatedBy FROM dbo.SalesReturns r JOIN dbo.ReturnDetails d ON d.SalesReturnId=r.SalesReturnId WHERE r.ReturnCode LIKE 'CDA-%' AND r.Status='APPROVED' ORDER BY r.SalesReturnId DESC"
            :"SELECT TOP(1) r.PurchaseReturnId,d.PurchaseReturnDetailId,r.WarehouseId,r.CreatedBy FROM dbo.PurchaseReturns r JOIN dbo.PurchaseReturnDetails d ON d.PurchaseReturnId=r.PurchaseReturnId WHERE r.ReturnCode LIKE 'SDA-%' AND r.Status='APPROVED' ORDER BY r.PurchaseReturnId DESC";
        await using var reader=await command.ExecuteReaderAsync();
        if(!await reader.ReadAsync())throw new Exception("Expected SQL fixture return was not found.");
        return new(reader.GetInt32(0),reader.GetInt32(1),reader.GetInt32(2),reader.GetInt32(3));
    }

    private static async Task<int> CountDraftsAsync(string connection,string kind,int id)
    {
        await using var sql=new SqlConnection(connection);await sql.OpenAsync();await using var command=sql.CreateCommand();
        command.CommandText=kind=="customer"?"SELECT COUNT(*) FROM dbo.SalesReturnLotDrafts WHERE SalesReturnId=@id":"SELECT COUNT(*) FROM dbo.PurchaseReturnLotDrafts WHERE PurchaseReturnId=@id";
        command.Parameters.AddWithValue("@id",id);return Convert.ToInt32(await command.ExecuteScalarAsync(),System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed record PostingState(int Postings,int LotPostings,decimal Quantity,decimal LotQuantity,decimal HistoryQuantity,decimal LotHistoryQuantity);
    private static async Task<PostingState> ReadPostingStateAsync(string connection,string kind,int id)
    {
        string detail=kind=="customer"?"ReturnDetails":"PurchaseReturnDetails";
        string key=kind=="customer"?"SalesReturnId":"PurchaseReturnId";
        string frozen=kind=="customer"?"SalesReturnLotPostings":"PurchaseReturnLotPostings";
        await using var sql=new SqlConnection(connection);await sql.OpenAsync();await using var cmd=sql.CreateCommand();
        cmd.CommandText=$"""
            SELECT (SELECT COUNT(*) FROM dbo.StockPostings WHERE {key}=@id),
                (SELECT COUNT(*) FROM dbo.{frozen} WHERE {key}=@id),
                (SELECT COALESCE(SUM(s.Quantity),0) FROM dbo.Stock s WHERE EXISTS(SELECT 1 FROM dbo.{detail} d WHERE d.{key}=@id AND d.ProductId=s.ProductId)),
                (SELECT COALESCE(SUM(s.Quantity),0) FROM dbo.StockLotBalances s WHERE EXISTS(SELECT 1 FROM dbo.{detail} d WHERE d.{key}=@id AND d.ProductId=s.ProductId)),
                (SELECT COALESCE(SUM(h.QuantityChange),0) FROM dbo.StockHistory h JOIN dbo.StockPostings p ON p.PostingId=h.PostingId WHERE p.{key}=@id),
                (SELECT COALESCE(SUM(h.QuantityChange),0) FROM dbo.LotStockHistory h JOIN dbo.StockPostings p ON p.PostingId=h.PostingId WHERE p.{key}=@id)
            """;
        cmd.Parameters.AddWithValue("@id",id);await using var reader=await cmd.ExecuteReaderAsync();await reader.ReadAsync();
        return new(reader.GetInt32(0),reader.GetInt32(1),reader.GetDecimal(2),reader.GetDecimal(3),reader.GetDecimal(4),reader.GetDecimal(5));
    }

    private static WebApplicationFactory<global::Program> Factory(string connection,string enabled,string user,int employeeId=1)=>new WebApplicationFactory<global::Program>().WithWebHostBuilder(host=>
    {
        host.UseEnvironment("Development");
        host.UseContentRoot(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../..")));
        host.ConfigureAppConfiguration((_,config)=>config.AddInMemoryCollection(new Dictionary<string,string?>
        { ["ConnectionStrings:DefaultConnection"]=connection,[ReturnLotHttpGate.ConfigurationKey]=enabled }));
        host.ConfigureTestServices(services=>
        {
            services.RemoveAll<WarehouseDbContext>();
            services.AddScoped(_=>new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options));
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.Configure<KeyManagementOptions>(o=>o.XmlRepository=new MemoryKeys());
            services.AddAuthentication(o=>{o.DefaultAuthenticateScheme="ReturnHttp";o.DefaultChallengeScheme="ReturnHttp";o.DefaultForbidScheme="ReturnHttp";})
                .AddScheme<AuthenticationSchemeOptions,ReturnHttpAuthentication>("ReturnHttp",_=>{});
            services.AddSingleton(new ReturnHttpUser(user,employeeId));
            services.AddLogging(b=>b.ClearProviders());
        });
    });

    private sealed record ReturnHttpUser(string Mode,int EmployeeId);
    private sealed class ReturnHttpActivation(string connection,int[] products):IAsyncDisposable
    {
        public static async Task<ReturnHttpActivation> CreateAsync(string connection,string kind,int returnId)
        {
            var catalog=new SqlConnectionStringBuilder(connection).InitialCatalog;
            if(!System.Text.RegularExpressions.Regex.IsMatch(catalog,@"\AQuanLyKho_Integration_Lots_(CustomerDraft|SupplierDraft)_Http_20261202_Run[0-9]+\z"))
                throw new InvalidOperationException("HTTP activation requires a dedicated new Http copy; preserve baseline databases.");
            await using var sql=new SqlConnection(connection);await sql.OpenAsync();
            await using var command=sql.CreateCommand();
            command.CommandText=kind=="customer"
                ?"SELECT DISTINCT d.ProductId FROM dbo.ReturnDetails d JOIN dbo.Products p ON p.ProductId=d.ProductId WHERE d.SalesReturnId=@id AND p.ProductCode LIKE 'CDA-%'"
                :"SELECT DISTINCT d.ProductId FROM dbo.PurchaseReturnDetails d JOIN dbo.Products p ON p.ProductId=d.ProductId WHERE d.PurchaseReturnId=@id AND p.ProductCode LIKE 'SDA-%'";
            command.Parameters.AddWithValue("@id",returnId);
            var ids=new List<int>();await using(var reader=await command.ExecuteReaderAsync())while(await reader.ReadAsync())ids.Add(reader.GetInt32(0));
            if(ids.Count!=1)throw new InvalidOperationException("Exactly one known synthetic SKU is required.");
            command.Parameters.Clear();command.Parameters.AddWithValue("@product",ids[0]);
            command.CommandText="""
                SET XACT_ABORT ON;
                BEGIN TRANSACTION;
                IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                        AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                    THROW 53902,'HTTP copy activation preconditions changed.',1;
                ALTER TABLE dbo.ProductLotSettings DROP CONSTRAINT CK_ProductLotSettings_ActivationPending;
                UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId=@product;
                COMMIT;
                """;
            await command.ExecuteNonQueryAsync();return new(connection,ids.ToArray());
        }
        public async ValueTask DisposeAsync()
        {
            await using var sql=new SqlConnection(connection);await sql.OpenAsync();await using var command=sql.CreateCommand();
            command.Parameters.AddWithValue("@product",products.Single());
            command.CommandText="""
                SET XACT_ABORT ON;
                BEGIN TRANSACTION;
                UPDATE dbo.ProductLotSettings SET TrackingEnabled=0 WHERE ProductId=@product;
                ALTER TABLE dbo.ProductLotSettings WITH CHECK ADD CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0);
                ALTER TABLE dbo.ProductLotSettings WITH CHECK CHECK CONSTRAINT CK_ProductLotSettings_ActivationPending;
                COMMIT;
                """;
            await command.ExecuteNonQueryAsync();Console.WriteLine("PASS LOT-RETURN-HTTP-ACTIVATION-RESTORED tracking off and CHECK trusted in dedicated HTTP copy");
        }
    }
    private sealed class MemoryKeys:IXmlRepository
    {
        private readonly List<System.Xml.Linq.XElement> elements=[];
        public IReadOnlyCollection<System.Xml.Linq.XElement> GetAllElements(){lock(elements)return elements.Select(x=>new System.Xml.Linq.XElement(x)).ToArray();}
        public void StoreElement(System.Xml.Linq.XElement element,string friendlyName){lock(elements)elements.Add(new System.Xml.Linq.XElement(element));}
    }
    private sealed class ReturnHttpAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,System.Text.Encodings.Web.UrlEncoder encoder,ReturnHttpUser user)
        :AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if(string.IsNullOrWhiteSpace(user.Mode))return Task.FromResult(AuthenticateResult.NoResult());
            var claims=new List<Claim>{new(ClaimTypes.NameIdentifier,"8"),new(ClaimTypes.Name,"return-http"),new(Access.EmployeeClaim,user.EmployeeId.ToString(System.Globalization.CultureInfo.InvariantCulture))};
            if(user.Mode=="admin")claims.Add(new(ClaimTypes.Role,Access.Admin));
            claims.Add(new(Access.PermissionClaim,Access.WarehouseRead));
            if(user.Mode!="reader")claims.Add(new(Access.PermissionClaim,Access.ReturnWrite));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims,Scheme.Name)),Scheme.Name)));
        }
    }
}
