using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuanLyKho.Data;

namespace QuanLyKho.IntegrationTests;

internal static partial class IntegrationRunner
{
    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    public static async Task<int> Main()
    {
        if(Environment.GetEnvironmentVariable("QLK_ROLES_TESTS")=="1")
        {
            try{return await RoleAcceptance.RunAsync();}
            catch(Exception ex){Console.Error.WriteLine("FAIL ROLES "+ex);return 1;}
        }
        if (Environment.GetEnvironmentVariable("QLK_PREPARE_ACCOUNTS_TESTS") == "1")
        {
            if(Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
                .Any(e=>e.Key is string name && name.StartsWith("QLK_") && name.EndsWith("_TESTS") && name!="QLK_PREPARE_ACCOUNTS_TESTS" && e.Value?.ToString()=="1"))
                return 2;
            var connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")??"";
            var qaPassword=Environment.GetEnvironmentVariable("QLK_TEST_PASSWORD")??"";
            if(!Guid.TryParseExact(qaPassword,"N",out _))return 2;
            await IsolatedCopy.RequireAsync(connection, new SqlConnectionStringBuilder(connection).InitialCatalog.StartsWith("QuanLyKho_Integration_Lots_",StringComparison.Ordinal));
            await using var qa=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options);
            var hasher=new Microsoft.AspNetCore.Identity.PasswordHasher<QuanLyKho.Models.WarehouseUser>();
            var users=await qa.Users.Where(u=>u.IsActive).ToArrayAsync();
            foreach(var user in users)user.PasswordHash=hasher.HashPassword(user,qaPassword);
            await qa.SaveChangesAsync();
            Console.WriteLine($"Prepared {users.Length} test logins in marked QA copy.");
            return 0;
        }
        if (Environment.GetEnvironmentVariable("QLK_UPGRADE_TESTS") == "1")
        {
            if(Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
                .Any(e=>e.Key is string name && name.StartsWith("QLK_") && name.EndsWith("_TESTS") && name!="QLK_UPGRADE_TESTS" && e.Value?.ToString()=="1"))
                return 2;
            try { return await UpgradeAcceptance.RunAsync(); }
            catch(Exception ex) { Console.Error.WriteLine("FAIL UPGRADE "+ex); return 1; }
        }
        if (Environment.GetEnvironmentVariable("QLK_COUNT_SHORTAGE_TESTS") == "1")
        {
            if (Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().Any(e =>
                e.Key is string key && key.StartsWith("QLK_",StringComparison.Ordinal) && key.EndsWith("_TESTS",StringComparison.Ordinal)
                && key != "QLK_COUNT_SHORTAGE_TESTS" && e.Value?.ToString() == "1"))
            { Console.Error.WriteLine("Choose only the count-shortage suite. No SQL sent."); return 2; }
            try { return await CountShortageWorkflowTests.RunAsync(); }
            catch(Exception e) { Console.Error.WriteLine("FAIL COUNT-SHORTAGE: "+e); return 1; }
        }
        if (Environment.GetEnvironmentVariable("QLK_COMPANY_NUMBERS_TESTS") == "1")
        {
            if (Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().Any(e =>
                e.Key is string key && key.StartsWith("QLK_", StringComparison.Ordinal) && key.EndsWith("_TESTS", StringComparison.Ordinal)
                && key != "QLK_COMPANY_NUMBERS_TESTS" && e.Value?.ToString() == "1"))
            { Console.Error.WriteLine("Choose only the company/number suite. No SQL sent."); return 2; }
            try { return await CompanyNumberTests.RunAsync(); }
            catch (Exception error) { Console.Error.WriteLine("FAIL COMPANY-NUMBERS: " + error); return 1; }
        }
        if (Environment.GetEnvironmentVariable("QLK_DEMO_QUICK_LOGIN_TESTS") == "1")
        {
            if (Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().Any(e =>
                e.Key is string key && key.StartsWith("QLK_", StringComparison.Ordinal) && key.EndsWith("_TESTS", StringComparison.Ordinal)
                && key != "QLK_DEMO_QUICK_LOGIN_TESTS" && e.Value?.ToString() == "1"))
            { Console.Error.WriteLine("Choose only the quick login suite. No SQL sent."); return 2; }
            try { return await DemoQuickLoginTests.RunAsync(); }
            catch (Exception error) { Console.Error.WriteLine("FAIL QUICK-LOGIN: " + error); return 1; }
        }
        if(Environment.GetEnvironmentVariable("QLK_DEPARTMENT_REQUEST_TESTS")=="1")
        {
            if(Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().Any(e=>e.Key is string k&&k.StartsWith("QLK_",StringComparison.Ordinal)&&k.EndsWith("_TESTS",StringComparison.Ordinal)&&k!="QLK_DEPARTMENT_REQUEST_TESTS"&&e.Value?.ToString()=="1"))
            {Console.Error.WriteLine("Choose only the department suite. No SQL sent.");return 2;}
            try{return await DepartmentRequestTests.RunAsync();}catch(Exception error){Console.Error.WriteLine("FAIL DEPARTMENT: "+error);return 1;}
        }
        if (Environment.GetEnvironmentVariable("QLK_ARCHITECTURE_REGRESSION_TESTS") == "1")
        {
            bool anotherSuite = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
                .Any(entry => entry.Key is string key && key.StartsWith("QLK_", StringComparison.Ordinal)
                    && key.EndsWith("_TESTS", StringComparison.Ordinal) && key != "QLK_ARCHITECTURE_REGRESSION_TESTS"
                    && entry.Value?.ToString() == "1");
            if (anotherSuite) { Console.Error.WriteLine("Choose exactly one architecture suite. No SQL sent."); return 2; }
            try { return await ArchitectureRegressionTests.RunAsync(); }
            catch (Exception error) { Console.Error.WriteLine("FAIL ARCHITECTURE: " + error); return 1; }
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_REPORT_HTTP_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_REPORT_TESTS","QLK_LOT_REPORT_UI_TESTS","QLK_LOT_RETURN_HTTP_TESTS","QLK_LOT_CUSTOMER_RETURN_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_UNIT_TESTS"}
                .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one report HTTP suite. No SQL sent by the runner guard.");return 2;}
            try{return await ReturnLotHttpTests.RunReportHttpAsync();}
            catch(Exception error){Console.Error.WriteLine("FAIL LOT-REPORT-HTTP: "+error);return 1;}
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_REPORT_UI_TESTS")=="1")
        {
            try { return await CustomerReturnLotUiRenderTests.RunReportsAsync(); }
            catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_REPORT_TESTS")=="1")
        {
            try { LotReportTests.Run(); LotPilotScenario.Run(); return 0; }
            catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_RETURN_HTTP_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_CUSTOMER_RETURN_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_UNIT_TESTS","QLK_LOT_CUSTOMER_RETURN_UI_TESTS","QLK_LOT_SOURCE_HTTP_TESTS","QLK_LOT_RECEIVE_UI_TESTS","QLK_LOT_RECEIVE_HTTP_TESTS"}
                .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one return HTTP suite. No SQL sent by the runner guard.");return 2;}
            try{return await ReturnLotHttpTests.RunAsync();}
            catch(Exception error){Console.Error.WriteLine("FAIL LOT-RETURN-HTTP: "+error);return 1;}
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_CUSTOMER_RETURN_DRAFT_SQL_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_CUSTOMER_RETURN_UI_TESTS","QLK_LOT_SOURCE_HTTP_TESTS","QLK_LOT_RECEIVE_UI_TESTS","QLK_LOT_RECEIVE_HTTP_TESTS",
                "QLK_LOT_UNIT_TESTS","QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_COUNT_DRAFT_SQL_TESTS",
                "QLK_LOT_COUNT_APPROVAL_SQL_TESTS","QLK_LOT_COUNT_POST_SQL_TESTS","QLK_LOT_TRANSFER_DRAFT_SQL_TESTS",
                "QLK_LOT_TRANSFER_POST_SQL_TESTS","QLK_LOT_TRANSFER_RECEIVE_DRAFT_SQL_TESTS","QLK_LOT_TRANSFER_RECEIVE_POST_SQL_TESTS"}
                .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one customer-return draft SQL suite. No SQL sent.");return 2;}
            return await CustomerReturnLotDraftSqlTests.RunAsync();
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_CUSTOMER_RETURN_UI_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_SOURCE_HTTP_TESTS","QLK_LOT_RECEIVE_UI_TESTS","QLK_LOT_RECEIVE_HTTP_TESTS","QLK_LOT_UNIT_TESTS",
                "QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_COUNT_DRAFT_SQL_TESTS","QLK_LOT_COUNT_APPROVAL_SQL_TESTS",
                "QLK_LOT_COUNT_POST_SQL_TESTS","QLK_LOT_TRANSFER_DRAFT_SQL_TESTS","QLK_LOT_TRANSFER_POST_SQL_TESTS",
                "QLK_LOT_TRANSFER_RECEIVE_DRAFT_SQL_TESTS","QLK_LOT_TRANSFER_RECEIVE_POST_SQL_TESTS"}.Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one customer-return UI fixture. No SQL sent.");return 2;}
            try{return await CustomerReturnLotUiRenderTests.RunAsync();}
            catch(Exception error){Console.Error.WriteLine("FAIL LOT-CUSTOMER-RETURN-RAZOR: "+error);return 1;}
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_SOURCE_HTTP_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_UNIT_TESTS","QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_COUNT_DRAFT_SQL_TESTS","QLK_LOT_COUNT_APPROVAL_SQL_TESTS","QLK_LOT_COUNT_POST_SQL_TESTS","QLK_LOT_TRANSFER_DRAFT_SQL_TESTS","QLK_LOT_TRANSFER_POST_SQL_TESTS","QLK_LOT_TRANSFER_RECEIVE_DRAFT_SQL_TESTS","QLK_LOT_TRANSFER_RECEIVE_POST_SQL_TESTS","QLK_LOT_RECEIVE_HTTP_TESTS","QLK_LOT_RECEIVE_UI_TESTS"}.Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one source HTTP or another test suite. No SQL sent.");return 2;}
            try{return await TransferLotSourceHttpTests.RunAsync();}
            catch(Exception error){Console.Error.WriteLine("FAIL LOT-SOURCE-HTTP: "+error);return 1;}
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_RECEIVE_UI_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_UNIT_TESTS","QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_COUNT_DRAFT_SQL_TESTS","QLK_LOT_COUNT_APPROVAL_SQL_TESTS","QLK_LOT_COUNT_POST_SQL_TESTS","QLK_LOT_TRANSFER_DRAFT_SQL_TESTS","QLK_LOT_TRANSFER_POST_SQL_TESTS","QLK_LOT_TRANSFER_RECEIVE_DRAFT_SQL_TESTS","QLK_LOT_TRANSFER_RECEIVE_POST_SQL_TESTS","QLK_LOT_RECEIVE_HTTP_TESTS"}.Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one UI fixture or another test suite. No SQL sent.");return 2;}
            try{return await TransferLotReceiveUiRenderTests.RunAsync();}
            catch(Exception error){Console.Error.WriteLine("FAIL LOT-RECEIVE-RAZOR: "+error);return 1;}
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_RECEIVE_HTTP_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_UNIT_TESTS","QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_COUNT_DRAFT_SQL_TESTS","QLK_LOT_COUNT_APPROVAL_SQL_TESTS","QLK_LOT_COUNT_POST_SQL_TESTS","QLK_LOT_TRANSFER_DRAFT_SQL_TESTS","QLK_LOT_TRANSFER_POST_SQL_TESTS","QLK_LOT_TRANSFER_RECEIVE_DRAFT_SQL_TESTS","QLK_LOT_TRANSFER_RECEIVE_POST_SQL_TESTS"}
                .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one HTTP boundary or another test suite. No SQL sent.");return 2;}
            try{return await TransferLotReceiveHttpTests.RunAsync();}
            catch(Exception error){Console.Error.WriteLine("FAIL LOT-RECEIVE-HTTP: "+error);return 1;}
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_TRANSFER_RECEIVE_POST_SQL_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_UNIT_TESTS","QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_COUNT_DRAFT_SQL_TESTS","QLK_LOT_COUNT_APPROVAL_SQL_TESTS","QLK_LOT_COUNT_POST_SQL_TESTS","QLK_LOT_TRANSFER_DRAFT_SQL_TESTS","QLK_LOT_TRANSFER_POST_SQL_TESTS","QLK_LOT_TRANSFER_RECEIVE_DRAFT_SQL_TESTS"}
                .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one receipt posting SQL or another test suite. No SQL sent.");return 2;}
            return await TransferLotReceivePostingSqlTests.RunAsync();
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_TRANSFER_RECEIVE_DRAFT_SQL_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_UNIT_TESTS","QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_COUNT_DRAFT_SQL_TESTS","QLK_LOT_COUNT_APPROVAL_SQL_TESTS","QLK_LOT_COUNT_POST_SQL_TESTS","QLK_LOT_TRANSFER_DRAFT_SQL_TESTS","QLK_LOT_TRANSFER_POST_SQL_TESTS"}
                .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one receipt draft SQL or another test suite. No SQL sent.");return 2;}
            return await TransferLotReceiveDraftSqlTests.RunAsync();
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_TRANSFER_POST_SQL_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_UNIT_TESTS","QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_COUNT_DRAFT_SQL_TESTS","QLK_LOT_COUNT_APPROVAL_SQL_TESTS","QLK_LOT_COUNT_POST_SQL_TESTS","QLK_LOT_TRANSFER_DRAFT_SQL_TESTS"}
                .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one transfer posting SQL or another test suite. No SQL sent.");return 2;}
            return await TransferLotPostingSqlTests.RunAsync();
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_TRANSFER_DRAFT_SQL_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_UNIT_TESTS","QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_COUNT_DRAFT_SQL_TESTS","QLK_LOT_COUNT_APPROVAL_SQL_TESTS","QLK_LOT_COUNT_POST_SQL_TESTS"}
                .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one transfer draft SQL or another test suite. No SQL sent.");return 2;}
            return await TransferLotDraftSqlTests.RunAsync();
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_COUNT_POST_SQL_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_UNIT_TESTS","QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_COUNT_DRAFT_SQL_TESTS","QLK_LOT_COUNT_APPROVAL_SQL_TESTS"}
                .Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one count posting SQL or another test suite. No SQL sent.");return 2;}
            return await LotCountPostingSqlTests.RunAsync();
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_COUNT_APPROVAL_SQL_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_UNIT_TESTS","QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS","QLK_LOT_COUNT_DRAFT_SQL_TESTS"}.Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one approval SQL or another test suite. No SQL sent.");return 2;}
            return await LotCountApprovalSqlTests.RunAsync();
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_COUNT_DRAFT_SQL_TESTS")=="1")
        {
            if(new[]{"QLK_LOT_UNIT_TESTS","QLK_LOT_DRAFT_SQL_TESTS","QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS"}.Any(name=>Environment.GetEnvironmentVariable(name)=="1"))
            {Console.Error.WriteLine("Choose exactly one count SQL, supplier SQL, receipt SQL or unit suite. No SQL sent.");return 2;}
            return await LotCountDraftSqlTests.RunAsync();
        }
        if(Environment.GetEnvironmentVariable("QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS")=="1")
        {
            if(Environment.GetEnvironmentVariable("QLK_LOT_UNIT_TESTS")=="1"||Environment.GetEnvironmentVariable("QLK_LOT_DRAFT_SQL_TESTS")=="1")
            {Console.Error.WriteLine("Choose exactly one supplier SQL, receipt SQL or unit suite. No SQL sent.");return 2;}
            return await LotSupplierReturnDraftSqlTests.RunAsync();
        }
        if (Environment.GetEnvironmentVariable("QLK_LOT_DRAFT_SQL_TESTS") == "1") return await LotReceiptDraftSqlTests.RunAsync();
        if (Environment.GetEnvironmentVariable("QLK_LOT_UNIT_TESTS") == "1")
        {
            LotAllocationTests.Run();
            LotReceiptTests.Run();
            LotReceiptDraftTests.Run();
            StockPostingErrorTests.Run();
            LotExportTests.Run();
            LotExportDraftTests.Run();
            CustomerReturnLotTests.Run();
            CustomerReturnLotDraftTests.Run();
            SupplierReturnLotTests.Run();
            SupplierReturnLotDraftTests.Run();
            TransferLotDispatchTests.Run();
            TransferLotReceiptTests.Run();
            TransferLotMoveTests.Run();
            TransferLotDraftTests.Run();
            TransferLotReceiveDraftTests.Run();
            TransferLotReceivePostingTests.Run();
            TransferLotReceiveStatusTests.Run();
            TransferLotSourcePostingTests.Run();
            LotCountTests.Run();
            LotCountDraftTests.Run();
            LotCountApprovalTests.Run();
            LotReportTests.Run();
            return LotOperationsTests.Run();
        }
        string? connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        string? password = Environment.GetEnvironmentVariable("QLK_TEST_PASSWORD");
        if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(password))
        {
            Console.Error.WriteLine("Provide an isolated SQL Server connection and QLK_TEST_PASSWORD for QA users.");
            return 2;
        }
        var builder = new SqlConnectionStringBuilder(connectionString);
        if (!Regex.IsMatch(builder.InitialCatalog, @"\AQuanLyKho_Integration_Acceptance(?:_[a-zA-Z0-9_]+)?\z"))
        {
            Console.Error.WriteLine("Integration runner requires an isolated QuanLyKho_Integration_Acceptance database.");
            return 2;
        }
        string projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        Environment.SetEnvironmentVariable("ASPNETCORE_TEST_CONTENTROOT_QUANLYKHO", projectRoot);
        var results = new List<object>();
        try
        {
            Require(DocumentRules.IsAmount(0m) && DocumentRules.IsAmount(.01m) && DocumentRules.IsAmount(9999999999999999.99m), "Valid decimal limits were rejected.");
            Require(!DocumentRules.IsAmount(-1m) && !DocumentRules.IsAmount(1.001m) && !DocumentRules.IsAmount(10000000000000000m), "Invalid decimal inputs were accepted.");
            results.Add(new { Test = "UNIT-AMOUNT", Passed = true });

            await using var factory = new WebApplicationFactory<global::Program>()
                .WithWebHostBuilder(host => host.UseEnvironment("Development"));
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var anonymous = await client.GetAsync("/");
            Require(anonymous.StatusCode == HttpStatusCode.Redirect &&
                anonymous.Headers.Location?.OriginalString.Contains("/Account/Login", StringComparison.Ordinal) == true, "Anonymous user was not challenged.");
            Require((await client.GetAsync("/css/site.css")).StatusCode == HttpStatusCode.OK, "Stylesheet missing.");
            Require((await client.GetAsync("/missing-integration-route")).StatusCode == HttpStatusCode.NotFound, "Missing route status is incorrect.");
            results.Add(new { Test = "BASE-02", Passed = true });

            using var missingToken = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["UserName"] = "operator", ["Password"] = password
            }));
            Require(missingToken.StatusCode == HttpStatusCode.BadRequest, "Missing antiforgery token was accepted.");
            results.Add(new { Test = "AUTH-03", Passed = true });

            string html = await client.GetStringAsync("/Account/Login");
            var token = TokenPattern().Match(html);
            Require(token.Success, "Login form has no antiforgery token.");
            using var invalidLogin = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["UserName"] = "operator", ["Password"] = "wrong-password",
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value)
            }));
            Require(invalidLogin.StatusCode == HttpStatusCode.OK &&
                WebUtility.HtmlDecode(await invalidLogin.Content.ReadAsStringAsync()).Contains("Tên đăng nhập hoặc mật khẩu không hợp lệ.", StringComparison.Ordinal),
                "Wrong password was not rejected.");

            html = await client.GetStringAsync("/Account/Login");
            token = TokenPattern().Match(html);
            using var login = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["UserName"] = "operator", ["Password"] = password,
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value)
            }));
            Require(login.StatusCode == HttpStatusCode.Redirect, "Valid login did not succeed.");
            html = await client.GetStringAsync("/Products?search=QA-PROD");
            Require(html.Contains("QA-PROD", StringComparison.Ordinal), "Product query did not return fixture.");
            results.Add(new { Test = "AUTH-01-LOGIN", Passed = true });

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<WarehouseDbContext>();
            int warehouseB = await db.Warehouses.Where(row => row.WarehouseCode == "QA-B").Select(row => row.WarehouseId).SingleAsync();
            var denied = await client.GetAsync("/Inventory?warehouseId=" + warehouseB);
            Require(denied.StatusCode == HttpStatusCode.Redirect &&
                denied.Headers.Location?.OriginalString.Contains("/Account/Denied", StringComparison.Ordinal) == true, "Cross warehouse request was not forbidden.");
            Require((await client.GetAsync(denied.Headers.Location)).StatusCode == HttpStatusCode.Forbidden, "Access denied page must return 403.");
            results.Add(new { Test = "AUTH-02-READ", Passed = true });

            var stock = await db.Stock.AsNoTracking().Select(row => new { row.WarehouseId, row.LocationId, row.ProductId, row.Quantity }).ToListAsync();
            var history = await db.StockHistory.AsNoTracking().GroupBy(row => new { row.WarehouseId, row.LocationId, row.ProductId })
                .Select(group => new { group.Key.WarehouseId, group.Key.LocationId, group.Key.ProductId, Quantity = group.Sum(row => row.QuantityChange) }).ToListAsync();
            var key = (int warehouse, int location, int product) => (warehouse, location, product);
            var balances = stock.ToDictionary(row => key(row.WarehouseId, row.LocationId, row.ProductId), row => row.Quantity);
            var changes = history.ToDictionary(row => key(row.WarehouseId, row.LocationId, row.ProductId), row => row.Quantity);
            Require(balances.All(row => changes.GetValueOrDefault(row.Key) == row.Value) &&
                changes.All(row => balances.GetValueOrDefault(row.Key) == row.Value), "Ledger and stock do not reconcile.");
            results.Add(new { Test = "LEDGER-01", Passed = true });

            html = await client.GetStringAsync("/Products");
            token = TokenPattern().Match(html);
            using var logout = await client.PostAsync("/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value)
            }));
            Require(logout.StatusCode == HttpStatusCode.Redirect, "Logout failed.");
            Require((await client.GetAsync("/Products")).StatusCode == HttpStatusCode.Redirect, "Logout did not revoke access.");
            results.Add(new { Test = "AUTH-01-LOGOUT", Passed = true });

            html = await client.GetStringAsync("/Account/Login");
            token = TokenPattern().Match(html);
            HttpResponseMessage? limited = null;
            for (int attempt = 0; attempt < 11; attempt++)
            {
                limited?.Dispose();
                limited = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["UserName"] = "operator", ["Password"] = "wrong-password",
                    ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value)
                }));
                if (limited.StatusCode == HttpStatusCode.TooManyRequests) break;
            }
            using (limited)
            {
                Require(limited?.StatusCode == HttpStatusCode.TooManyRequests && limited.Headers.RetryAfter is not null &&
                    (await limited.Content.ReadAsStringAsync()).Contains("quá nhiều lần", StringComparison.Ordinal), "Login rate limit or retry message missing.");
            }
            results.Add(new { Test = "AUTH-RATE-LIMIT", Passed = true });

            Console.WriteLine(JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}


