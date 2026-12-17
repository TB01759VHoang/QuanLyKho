using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class CompanyNumberTests
{
    public static async Task<int> RunAsync()
    {
        int checks = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new Exception(name);
            Console.WriteLine($"PASS COMPANY-{++checks:D2} {name}");
        }
        Check(InputNumbers.IsWhole(1m) && InputNumbers.IsWhole(InputNumbers.Maximum), "positive-whole-boundaries");
        Check(InputNumbers.IsWhole(0m), "zero-remains-valid-for-stock-and-counts");
        Check(!InputNumbers.IsWhole(-1m) && !InputNumbers.IsWhole(.5m) && !InputNumbers.IsWhole(1.001m), "negative-and-fractional-inputs-rejected");
        Check(!InputNumbers.IsWhole(InputNumbers.Maximum + 1m), "out-of-range-whole-number-rejected");
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "vi-VN", "en-US" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                Check(InputNumbers.Display(50.00m) == "50" && InputNumbers.Display(0.00m) == "0", "no-zero-decimal-suffix-" + culture);
                Check(InputNumbers.Display(-5.00m) == "-5" && InputNumbers.Display(1.25m).Contains("25"), "historical-fraction-and-ledger-sign-preserved-" + culture);
            }
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }

        string connection = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection") ?? "";
        await IsolatedCopy.RequireAsync(connection);
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development").UseContentRoot(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..")))
                .UseSetting("ConnectionStrings:DefaultConnection", connection).UseSetting("DemoQuickLogin:Enabled", "true")
                .UseSetting("DepartmentRequests:Enabled", "true");
            host.ConfigureTestServices(services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.AddLogging(logging => logging.ClearProviders());
                services.AddSingleton<IStartupFilter, LoopbackRequests>();
            });
        });
        using var scope = factory.Services.CreateScope();
        var validator = scope.ServiceProvider.GetRequiredService<IObjectModelValidator>();
        ModelStateDictionary Validate(object model)
        {
            var context = new ActionContext(new DefaultHttpContext { RequestServices = scope.ServiceProvider }, new RouteData(), new ActionDescriptor());
            validator.Validate(context, null, "", model);
            return context.ModelState;
        }
        Check(Validate(new OrderLineInput { ProductId = 1, Quantity = 1, UnitPrice = 100 }).IsValid, "whole-order-line-accepted-by-real-mvc-validator");
        Check(!Validate(new OrderLineInput { ProductId = 1, Quantity = .5m, UnitPrice = 100 }).IsValid, "fractional-order-quantity-rejected");
        Check(!Validate(new OrderLineInput { ProductId = 1, Quantity = 1, UnitPrice = 10.5m }).IsValid, "fractional-unit-price-rejected");
        Check(!Validate(new OrderLineInput { ProductId = 1, Quantity = 1, UnitPrice = 0 }).IsValid, "zero-unit-price-rejected");
        Check(Validate(new CountedInput { Id = 1, ActualQuantity = 0 }).IsValid, "zero-physical-count-accepted");
        Check(!Validate(new CountedInput { Id = 1, ActualQuantity = .5m }).IsValid, "fractional-physical-count-rejected");
        Check(Validate(new DepartmentLineInput { ProductId = 1, Quantity = 1 }).IsValid && !Validate(new DepartmentLineInput { ProductId = 1, Quantity = .5m }).IsValid, "global-metadata-covers-unannotated-department-field");
        Check(!Validate(new DepartmentIssueInput { LineId = 1, LocationId = 1, Quantity = -1 }).IsValid, "global-metadata-covers-negative-issue-field");
        Check(Validate(new ProductForm { MinStock = .5m }).ContainsKey("MinStock"), "global-metadata-covers-product-threshold");
        Check(Validate(new SupplierForm { CreditLimit = .5m }).ContainsKey("CreditLimit"), "global-metadata-covers-supplier-terms");
        Check(Validate(new SupplierItemForm { MinOrderQuantity = .5m }).ContainsKey("MinOrderQuantity"), "global-metadata-covers-supplier-moq");
        Check(!Validate(new TransferLotSourceHttpInput(1, 1, .5m, "0000000000000001")).IsValid,
            "positional-record-quantity-validation-without-property-metadata-conflict");

        await using var db = new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options);
        decimal beforeStock = await db.Stock.SumAsync(s => s.Quantity);
        int beforePostings = await db.StockPostings.CountAsync();
        int beforeRequests = await db.DepartmentRequests.CountAsync();
        int beforeOrders = await db.PurchaseOrders.CountAsync();
        using var adminClient = factory.CreateClient(new() { AllowAutoRedirect = false });
        var accounts = (await adminClient.GetFromJsonAsync<DemoAccount[]>("/DemoAccounts"))!;
        Check(accounts.Length == 21 && accounts.All(a => a.Department is not null), "all-company-accounts-have-departments");
        Check(accounts.All(a => !Regex.IsMatch(a.UserName, "^(req|head|other|pb|tp)[0-9]") && !a.FullName.Contains("kiểm thử", StringComparison.OrdinalIgnoreCase)), "no-generated-test-identities-in-picker");
        Check(accounts.Single(a => a.Id == 17).UserName == "linh.ketoan" && accounts.Single(a => a.Id == 18).Department == "Phòng Kế toán", "renamed-account-keeps-stable-id-and-department");
        async Task Login(HttpClient client, int id)
        {
            string token = Token(await client.GetStringAsync("/Account/Login"));
            using var response = await client.PostAsync("/DemoAccounts/Login", Form(new() { ["userId"] = id.ToString(), ["__RequestVerificationToken"] = token }));
            Check(response.StatusCode == HttpStatusCode.Redirect, "real-quick-login-" + id);
        }
        await Login(adminClient, 1);
        string home = WebUtility.HtmlDecode(await adminClient.GetStringAsync("/"));
        Check(!Regex.IsMatch(home, @"<td>\s*[0-9]+[.,]00\s*</td>"), "home-stock-cells-have-no-decimal-suffix");
        Check(home.Contains("<td>0</td>") && home.Contains("<td>50</td>"), "home-stock-zero-and-threshold-render-as-integers");
        foreach (string url in new[] { "/Purchases/Create", "/Sales/Create", "/Products/Edit/1", "/Suppliers/Edit/1", "/Counts/Create?warehouseId=1" })
        {
            using var response = await adminClient.GetAsync(url);
            Check(response.IsSuccessStatusCode, "real-form-renders-" + url);
            string html = await response.Content.ReadAsStringAsync();
            var numeric = Regex.Matches(html, "<input\\b[^>]*type=\"number\"[^>]*>", RegexOptions.IgnoreCase);
            Check(numeric.Count > 0 && numeric.All(m => m.Value.Contains("step=\"1\"") && !Regex.IsMatch(m.Value, "value=\"[0-9]+[.,]00\"")), "whole-number-input-attributes-" + url);
        }
        var product = await db.Products.AsNoTracking().SingleAsync(p => p.ProductId == 1);
        var productInput = new Dictionary<string, string>
        {
            ["Code"] = product.ProductCode, ["Name"] = product.ProductName, ["CategoryId"] = product.CategoryId.ToString(),
            ["UnitId"] = product.UnitId.ToString(), ["OriginType"] = product.OriginType, ["CountryOfOrigin"] = product.CountryOfOrigin ?? "",
            ["MinStock"] = ".5", ["ListPrice"] = "100", ["IsActive"] = "true",
            ["__RequestVerificationToken"] = Token(await adminClient.GetStringAsync("/Products/Edit/1"))
        };
        using (var invalid = await adminClient.PostAsync("/Products/Edit/1", Form(productInput)))
            Check(invalid.StatusCode == HttpStatusCode.OK && WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync()).Contains("số nguyên"), "server-rejects-fractional-product-threshold-without-js");
        Check((await db.Products.AsNoTracking().SingleAsync(p => p.ProductId == 1)).MinStock == product.MinStock, "rejected-threshold-does-not-change-product");
        int supplier = await db.Suppliers.Where(s => s.IsActive).Select(s => s.SupplierId).FirstAsync();
        foreach (var (quantity, price) in new[] { ("1.5", "100"), ("1", "100.5"), ("1", "0") })
        {
            using var invalid = await adminClient.PostAsync("/Purchases/Create", Form(new()
            {
                ["SupplierId"] = supplier.ToString(), ["WarehouseId"] = "1", ["Lines[0].ProductId"] = "1",
                ["Lines[0].Quantity"] = quantity, ["Lines[0].UnitPrice"] = price,
                ["__RequestVerificationToken"] = Token(await adminClient.GetStringAsync("/Purchases/Create"))
            }));
            Check(invalid.StatusCode == HttpStatusCode.OK && WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync()).Contains("số nguyên"), "server-rejects-invalid-purchase-" + quantity + "-" + price);
        }
        using var requester = factory.CreateClient(new() { AllowAutoRedirect = false });
        await Login(requester, 17);
        foreach (string quantity in new[] { ".5", "-1", "0" })
        {
            using var invalid = await requester.PostAsync("/DepartmentRequests/Create", Form(new()
            {
                ["WarehouseId"] = "1", ["Purpose"] = "Whole number rejection check", ["Lines[0].ProductId"] = "1",
                ["Lines[0].Quantity"] = quantity, ["intent"] = "submit",
                ["__RequestVerificationToken"] = Token(await requester.GetStringAsync("/DepartmentRequests/Create"))
            }));
            Check(invalid.StatusCode == HttpStatusCode.OK && WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync()).Contains("số nguyên"), "server-rejects-invalid-department-quantity-" + quantity);
        }
        int partial = await db.DepartmentRequests.Where(r => r.Status == "PARTIALLY_ISSUED").Select(r => r.RequestId).FirstAsync();
        int line = await db.DepartmentRequestLines.Where(l => l.RequestId == partial).Select(l => l.LineId).FirstAsync();
        foreach (string quantity in new[] { ".5", "-1" })
        {
            using var invalid = await adminClient.PostAsync("/DepartmentRequests/Issue/" + partial, Form(new()
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["Lines[0].LineId"] = line.ToString(), ["Lines[0].LocationId"] = "1", ["Lines[0].Quantity"] = quantity,
                ["Lines[1].LineId"] = line.ToString(), ["Lines[1].LocationId"] = "1", ["Lines[1].Quantity"] = "1",
                ["__RequestVerificationToken"] = Token(await adminClient.GetStringAsync("/DepartmentRequests/Details/" + partial))
            }));
            Check(invalid.StatusCode == HttpStatusCode.OK && WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync()).Contains("số nguyên"), "invalid-mixed-issue-cannot-partially-post-" + quantity);
        }
        Check(await db.Stock.SumAsync(s => s.Quantity) == beforeStock && await db.StockPostings.CountAsync() == beforePostings, "invalid-submissions-do-not-move-stock-or-ledger");
        Check(await db.DepartmentRequests.CountAsync() == beforeRequests && await db.PurchaseOrders.CountAsync() == beforeOrders, "invalid-submissions-do-not-create-documents");
        Console.WriteLine($"COMPANY-NUMBERS PASSED: {checks} checks; 21 accounts; no business document or stock writes.");
        return 0;
    }

    private static FormUrlEncodedContent Form(Dictionary<string, string> values) => new(values);
    private static string Token(string html)
    {
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : throw new Exception("Missing antiforgery token.");
    }
    private sealed class LoopbackRequests : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, run) => { context.Connection.RemoteIpAddress = IPAddress.Loopback; return run(context); }); next(app);
        };
    }
}
