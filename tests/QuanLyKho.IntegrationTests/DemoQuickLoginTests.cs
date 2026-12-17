using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class DemoQuickLoginTests
{
    public static async Task<int> RunAsync()
    {
        int checks = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new Exception(name);
            Console.WriteLine($"PASS QUICK-{++checks:D2} {name}");
        }
        bool Allowed(string environment = "Development", bool enabled = true,
            string catalog = "QuanLyKho_Integration_Test", string host = "localhost", string? ip = "127.0.0.1",
            string? connection = null)
        {
            var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DemoQuickLogin:Enabled"] = enabled.ToString(),
                ["ConnectionStrings:DefaultConnection"] = connection ?? $"Server=unused;Database={catalog};Integrated Security=true"
            }).Build();
            var context = new DefaultHttpContext();
            context.Request.Host = new HostString(host);
            context.Connection.RemoteIpAddress = ip is null ? null : IPAddress.Parse(ip);
            return new DemoQuickLoginGate(settings, new EnvironmentStub { EnvironmentName = environment }).Allows(context);
        }
        Check(Allowed(), "local-opted-in-qa-allowed");
        Check(Allowed(host: "127.0.0.1:51866") && Allowed(host: "[::1]:51866", ip: "::1") && Allowed(ip: "::ffff:127.0.0.1"), "loopback-ipv4-ipv6-supported");
        Check(!Allowed(enabled: false), "disabled-by-configuration");
        Check(!Allowed(environment: "Production") && !Allowed(environment: "Staging"), "never-production-or-staging");
        Check(!Allowed(catalog: "WarehouseManagement_Detailed") && !Allowed(catalog: "Customer_QuanLyKho_Integration_Test"), "reject-real-or-deceptive-database-name");
        Check(!Allowed(connection: "not a sql connection string"), "invalid-connection-fails-closed");
        Check(!Allowed(ip: "192.168.1.5") && !Allowed(ip: null), "reject-remote-and-unknown-address");
        Check(!Allowed(host: "attacker.example") && !Allowed(host: "localhost.attacker.example"), "reject-dns-rebinding-hosts");

        string connection = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection") ?? "";
        await IsolatedCopy.RequireAsync(connection);
        await using var db = new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options);
        string tag = "quick" + Guid.NewGuid().ToString("N")[..12];
        var staff = new Employee { EmployeeCode = tag, FullName = "Quick login inactive fixture", IsActive = false };
        db.Employees.Add(staff); await db.SaveChangesAsync();
        var locked = new WarehouseUser { UserName = tag + "locked", IsActive = false, PasswordHash = "unused" };
        var inactive = new WarehouseUser { UserName = tag + "staff", IsActive = true, EmployeeId = staff.EmployeeId, PasswordHash = "unused" };
        var roleless = new WarehouseUser { UserName = tag + "roleless", IsActive = true, PasswordHash = "unused" };
        try
        {
            db.Users.AddRange(locked, inactive, roleless); await db.SaveChangesAsync();
            WebApplicationFactory<Program> Factory(bool enabled) => new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            {
                host.UseEnvironment("Development").UseContentRoot(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..")))
                    .UseSetting("ConnectionStrings:DefaultConnection", connection).UseSetting("DemoQuickLogin:Enabled", enabled.ToString())
                    .UseSetting("DepartmentRequests:Enabled", "true");
                host.ConfigureTestServices(services =>
                {
                    services.AddDataProtection().UseEphemeralDataProtectionProvider();
                    services.AddLogging(logging => logging.ClearProviders());
                    services.AddSingleton<IStartupFilter, LoopbackRequests>();
                });
            });
            using (var disabled = Factory(false))
            using (var client = disabled.CreateClient(new() { AllowAutoRedirect = false }))
            {
                Check((await client.GetAsync("/DemoAccounts")).StatusCode == HttpStatusCode.NotFound, "disabled-directory-route-404");
                string html = await client.GetStringAsync("/Account/Login");
                Check(!html.Contains("data-demo-open"), "disabled-ui-not-rendered");
                string token = Token(html);
                using var response = await client.PostAsync("/DemoAccounts/Login", Form(1, token));
                Check(response.StatusCode == HttpStatusCode.NotFound && !HasAuthCookie(response), "disabled-sign-in-route-404-no-cookie");
            }
            using var factory = Factory(true);
            using var browser = factory.CreateClient(new() { AllowAutoRedirect = false });
            using var directoryResponse = await browser.GetAsync("/DemoAccounts");
            string json = await directoryResponse.Content.ReadAsStringAsync();
            var directory = (await directoryResponse.Content.ReadFromJsonAsync<DemoAccount[]>())!;
            Check(directoryResponse.IsSuccessStatusCode && directoryResponse.Headers.CacheControl?.NoStore == true, "directory-no-store");
            Check(!json.Contains("password", StringComparison.OrdinalIgnoreCase) && !json.Contains("unused"), "no-password-or-hash-in-response");
            Check(directory.Length == await db.Users.CountAsync(), "all-database-accounts-listed");
            var admin = directory.Single(a => a.UserName == "admin");
            var manager = directory.Single(a => a.UserName == "manager");
            var requester = directory.First(a => a.CanLogin && a.Roles.Contains("Nhân viên phòng ban"));
            Check(admin.AllWarehouses && admin.Roles.Contains("Quản trị viên") && admin.Functions.Contains("Quản lý tài khoản, vai trò và cấu hình hệ thống"), "admin-shows-full-access");
            Check(manager.Warehouses.Length == 2 && manager.Functions.Contains(PermissionLabels.All[Access.DepartmentWarehouseApprove]), "manager-scope-and-actual-functions");
            Check(requester.Department is not null && requester.Functions.Contains(PermissionLabels.All[Access.DepartmentCreate]) && !requester.Functions.Contains(PermissionLabels.All[Access.PostExport]), "department-functions-do-not-invent-rights");
            Check(!directory.Single(a => a.Id == locked.UserId).CanLogin && !directory.Single(a => a.Id == inactive.UserId).CanLogin, "unavailable-accounts-listed-but-disabled");
            var staffAccount = directory.Single(a => a.UserName == "operator");
            Check(staffAccount.Warehouses.Length == 1 && staffAccount.Functions.Contains("Xác nhận xuất chuyển kho liên kho") && !staffAccount.Functions.Contains(PermissionLabels.All[Access.PostExport]), "warehouse-staff-special-transfer-rights");
            using (var response = await browser.GetAsync($"/DemoAccounts/Login?userId={admin.Id}"))
                Check(response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound && !HasAuthCookie(response), "get-cannot-sign-in");
            using (var response = await browser.PostAsync("/DemoAccounts/Login", new FormUrlEncodedContent(new Dictionary<string, string> { ["userId"] = admin.Id.ToString() })))
                Check(response.StatusCode == HttpStatusCode.BadRequest && !HasAuthCookie(response), "csrf-required");
            async Task<string> FreshToken()
            {
                using var page = await browser.GetAsync("/Account/Login");
                return Token(page.StatusCode == HttpStatusCode.Redirect ? await browser.GetStringAsync("/") : await page.Content.ReadAsStringAsync());
            }
            async Task<HttpResponseMessage> Login(int id) => await browser.PostAsync("/DemoAccounts/Login", Form(id, await FreshToken()));
            using (var response = await Login(-1)) Check(response.StatusCode == HttpStatusCode.BadRequest && !HasAuthCookie(response), "invalid-id-rejected");
            using (var response = await Login(int.MaxValue)) Check(response.StatusCode == HttpStatusCode.Redirect && !HasAuthCookie(response), "missing-account-cannot-sign-in");
            using (var response = await Login(locked.UserId)) Check(response.StatusCode == HttpStatusCode.Redirect && !HasAuthCookie(response), "locked-account-rechecked-on-post");
            using (var response = await Login(inactive.UserId)) Check(response.StatusCode == HttpStatusCode.Redirect && !HasAuthCookie(response), "inactive-employee-rechecked-on-post");
            using (var response = await Login(admin.Id)) Check(response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location?.ToString() == "/" && HasAuthCookie(response), "one-post-signs-in-without-password");
            Check((await browser.GetAsync("/Administration")).IsSuccessStatusCode, "real-admin-cookie-authorizes-administration");
            string adminToken = await FreshToken();
            using (var response = await browser.PostAsync("/DemoAccounts/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["userId"] = manager.Id.ToString(), ["__RequestVerificationToken"] = adminToken, ["role"] = "Admin", ["returnUrl"] = "https://attacker.example" })))
                Check(response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location?.ToString() == "/", "switch-ignores-forged-role-and-external-return-url");
            using (var denied = await browser.GetAsync("/Administration"))
            {
                Console.WriteLine($"AUTHORIZATION after switch: {(int)denied.StatusCode} {denied.Headers.Location}");
                Check(IsDenied(denied), "switch-removes-old-admin-privileges");
            }
            Check((await browser.GetFromJsonAsync<DemoAccount[]>("/DemoAccounts"))!.Single(a => a.Id == manager.Id).IsCurrent, "current-account-marker-refreshed");
            using (var response = await Login(requester.Id)) Check(response.StatusCode == HttpStatusCode.Redirect, "switch-to-department-requester");
            Check((await browser.GetAsync("/DepartmentRequests")).IsSuccessStatusCode, "department-cookie-can-open-own-workflow");
            using (var response = await Login(roleless.UserId)) Check(response.StatusCode == HttpStatusCode.Redirect, "roleless-system-account-matches-normal-auth-contract");
            using (var denied = await browser.GetAsync("/DepartmentRequests"))
                Check(IsDenied(denied), "roleless-account-does-not-inherit-department-permissions");
            using (var logout = await browser.PostAsync("/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = await FreshToken() })))
                Check(logout.StatusCode == HttpStatusCode.Redirect, "normal-logout-still-works");
            using (var response = await browser.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["UserName"] = "admin", ["Password"] = Environment.GetEnvironmentVariable("QLK_TEST_PASSWORD") ?? "123456", ["__RequestVerificationToken"] = await FreshToken() })))
                Check(response.StatusCode == HttpStatusCode.Redirect && HasAuthCookie(response), "normal-password-login-still-works");
            using (var limited = await Login(manager.Id))
                Check(limited.StatusCode == HttpStatusCode.TooManyRequests && limited.Headers.RetryAfter is not null, "quick-login-shares-login-rate-limit");
            Console.WriteLine($"QUICK-LOGIN PASSED: {checks} checks; {directory.Length} accounts; temporary fixtures removed in finally.");
            return 0;
        }
        finally
        {
            await db.Users.Where(u => u.UserName.StartsWith(tag)).ExecuteDeleteAsync();
            await db.Employees.Where(e => e.EmployeeId == staff.EmployeeId).ExecuteDeleteAsync();
        }
    }

    private static string Token(string html) => WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value) is string token && token.Length > 0
        ? token : throw new Exception("Missing real antiforgery token.");
    private static FormUrlEncodedContent Form(int id, string token) => new(new Dictionary<string, string>
    { ["userId"] = id.ToString(), ["__RequestVerificationToken"] = token });
    private static bool HasAuthCookie(HttpResponseMessage response) => response.Headers.TryGetValues("Set-Cookie", out var cookies)
        && cookies.Any(c => c.StartsWith("QuanLyKho.Session=", StringComparison.Ordinal));
    private static bool IsDenied(HttpResponseMessage response) => response.StatusCode == HttpStatusCode.Forbidden ||
        response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location is { } location &&
        (location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString.Split('?')[0]) == "/Account/Denied";

    private sealed class LoopbackRequests : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, run) => { context.Connection.RemoteIpAddress = IPAddress.Loopback; return run(context); });
            next(app);
        };
    }
    private sealed class EnvironmentStub : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "QuanLyKho";
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
