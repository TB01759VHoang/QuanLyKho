using System.Data.Common;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class ArchitectureRegressionTests
{
    public static async Task<int> RunAsync()
    {
        string connection = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection") ?? "";
        if (!new SqlConnectionStringBuilder(connection).InitialCatalog.StartsWith("QuanLyKho_Integration_Lots_", StringComparison.Ordinal))
            throw new InvalidOperationException("Use an existing isolated lot QA database. No database is created or modified by this suite.");
        bool baseline = Environment.GetEnvironmentVariable("QLK_ARCHITECTURE_BASELINE") == "1";
        var counter = new ReadCounter();
        var warnings = new List<string>();
        var options = new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection)
            .AddInterceptors(counter).LogTo(warnings.Add, LogLevel.Warning);
        if (!baseline) options.ConfigureWarnings(w => w.Throw(SqlServerEventId.DecimalTypeDefaultWarning));
        await using var db = new WarehouseDbContext(options.Options);
        var service = new AccountAccess(db);
        var accounts = await db.Users.AsNoTracking().OrderBy(u => u.UserId).ToArrayAsync();
        Assert(accounts.Length >= 5, "Expected the existing project QA accounts.");
        int checks = 0;
        void Pass(string name) { Console.WriteLine($"PASS ARCH-{++checks:D2} {name}"); }
        foreach (var account in accounts)
        {
            counter.Reads = 0;
            var expected = await LegacyPrincipalAsync(db, account);
            int oldReads = counter.Reads;
            counter.Reads = 0;
            var actual = await service.PrincipalAsync(account, default);
            int newReads = counter.Reads;
            Assert(Claims(expected).SequenceEqual(Claims(actual)), "Principal claims changed.");
            Assert(newReads <= (baseline ? oldReads : account.EmployeeId.HasValue ? 2 : 1), "Principal query budget exceeded.");
            Console.WriteLine($"QUERY-BUDGET userId={account.UserId} legacy={oldReads} current={newReads}");
            Pass("principal-equivalence-and-query-budget");
        }
        var employeeAccount = accounts.First(a => a.IsActive && a.EmployeeId.HasValue && a.UserName != "admin");
        var noEmployee = Copy(employeeAccount); noEmployee.EmployeeId = null;
        var expectedNoEmployee = Claims(await LegacyPrincipalAsync(db, noEmployee));
        var actualNoEmployee = Claims(await service.PrincipalAsync(noEmployee, default));
        Assert(expectedNoEmployee.SequenceEqual(actualNoEmployee), "Unassigned account claims changed.");
        Pass("account-without-employee");
        var noRoles = Copy(employeeAccount); noRoles.UserId = int.MaxValue;
        var expectedNoRoles = Claims(await LegacyPrincipalAsync(db, noRoles));
        var actualNoRoles = Claims(await service.PrincipalAsync(noRoles, default));
        Assert(expectedNoRoles.SequenceEqual(actualNoRoles), "Roleless employee claims changed.");
        Pass("employee-without-roles");
        var inactive = Copy(employeeAccount); inactive.IsActive = false; counter.Reads = 0;
        Assert(await service.PrincipalAsync(inactive, default) is null && counter.Reads == 0, "Inactive account must be rejected without SQL.");
        Pass("inactive-account-rejected-before-sql");
        var missingEmployee = Copy(employeeAccount); missingEmployee.EmployeeId = int.MaxValue;
        Assert(await service.PrincipalAsync(missingEmployee, default) is null, "Missing employee accepted.");
        Pass("missing-employee-rejected");

        var fresh = await service.PrincipalAsync(employeeAccount, default) ?? throw new Exception("Active account rejected.");
        var stale = new ClaimsPrincipal(new ClaimsIdentity(fresh.Claims.Append(new Claim(Access.PermissionClaim, "OBSOLETE_PERMISSION"))
            .Append(new Claim(Access.WarehouseClaim, "2147483647")), CookieAuthenticationDefaults.AuthenticationScheme));
        var refreshed = Context(stale); counter.Reads = 0;
        await service.ValidatePrincipal(refreshed);
        int callbackReads = counter.Reads;
        Assert(Claims(fresh).SequenceEqual(Claims(refreshed.Principal)), "Cookie kept stale grants.");
        Assert(callbackReads <= (baseline ? 5 : 3), "Cookie validation query budget exceeded.");
        Console.WriteLine($"COOKIE-QUERY-BUDGET current={callbackReads}");
        Pass("cookie-refresh-removes-stale-grants");
        var stalePassword = new ClaimsPrincipal(new ClaimsIdentity(fresh.Claims.Where(c => c.Type != "password_version")
            .Append(new Claim("password_version", "old-version")), CookieAuthenticationDefaults.AuthenticationScheme));
        var rejected = Context(stalePassword); counter.Reads = 0;
        await service.ValidatePrincipal(rejected);
        Assert(rejected.Principal is null && counter.Reads == 1, "Changed password must revoke the cookie after the account read.");
        Pass("password-version-revokes-cookie");
        var malformed = Context(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "invalid")], "test")));
        counter.Reads = 0; await service.ValidatePrincipal(malformed);
        Assert(malformed.Principal is null && counter.Reads == 0, "Malformed identity opened SQL.");
        Pass("malformed-cookie-rejected-before-sql");

        // Compiling these real EF SQL queries creates their ad-hoc result models. In the final
        // run the provider warning is an exception, so an implicit decimal mapping cannot pass.
        var admin = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role, Access.Admin)], "test"));
        _ = LotReportQueries.Expiring(db, admin, null, 30, null, DateTime.UtcNow).ToQueryString();
        _ = db.Database.SqlQuery<LotCardEvent>($"""
            SELECT CONVERT(bigint,1) PostingId,CONVERT(varchar(20),'IMPORT') ChangeType,
                CONVERT(datetime2,'2026-12-07') ChangedAt,CONVERT(decimal(18,2),1) QuantityChange,
                CONVERT(nvarchar(50),'QA') Employee
            """).Where(row => row.QuantityChange >= 0m).ToQueryString();
        Pass("report-mapping-compilation-final-run-rejects-defaults");
        const decimal boundary = 9999999999999999.99m;
        var card = await db.Database.SqlQuery<LotCardEvent>($"""
            SELECT CONVERT(bigint,1) PostingId,CONVERT(varchar(20),'EXPORT') ChangeType,
                CONVERT(datetime2,'2026-12-07') ChangedAt,CONVERT(decimal(18,2),{-boundary}) QuantityChange,
                CONVERT(nvarchar(50),'QA') Employee
            """).SingleAsync();
        Assert(card.QuantityChange == -boundary, "Ledger quantity lost precision at the SQL decimal(18,2) boundary.");
        var expiry = await db.Database.SqlQuery<LotExpiryReportSnapshot>($"""
            SELECT 1 WarehouseId,CONVERT(nvarchar(20),'QA') WarehouseCode,1 LocationId,CONVERT(nvarchar(20),'A') LocationCode,
                1 ProductId,CONVERT(nvarchar(20),'P') ProductCode,CONVERT(nvarchar(100),'QA') ProductName,
                1 LotId,CONVERT(nvarchar(80),'L') LotCode,CONVERT(decimal(18,2),{boundary}) Quantity,
                CONVERT(date,'2026-12-31') ExpiryDate,CONVERT(bit,0) IsQuarantine,CONVERT(date,'2026-12-07') WarehouseDate
            """).SingleAsync();
        Assert(expiry.Quantity == boundary, "Expiry quantity lost precision at the SQL decimal(18,2) boundary.");
        Pass("report-quantities-roundtrip-at-positive-and-negative-sql-boundary");
        if (!baseline)
        {
            string password = Environment.GetEnvironmentVariable("QLK_TEST_PASSWORD")
                ?? throw new InvalidOperationException("Provide QLK_TEST_PASSWORD for copied QA accounts. Never reset passwords from this suite.");
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            {
                host.UseEnvironment("Development").UseContentRoot(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..")))
                    .UseSetting("ConnectionStrings:DefaultConnection", connection);
                host.ConfigureTestServices(services =>
                {
                    services.AddDataProtection().UseEphemeralDataProtectionProvider();
                    services.AddLogging(logging => logging.ClearProviders());
                });
            });
            var warehouseIds = await db.Warehouses.Select(w => w.WarehouseId).OrderBy(id => id).Take(2).ToArrayAsync();
            Assert(warehouseIds.Length == 2, "Expected the two copied project warehouses.");
            int attempts=0;
            foreach (var account in accounts.Where(a => a.IsActive))
            {
                if(attempts++==10)
                {
                    Console.WriteLine("Waiting for the next real login rate-limit window.");
                    await Task.Delay(TimeSpan.FromSeconds(61));
                    attempts=1;
                }
                using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
                using var login = await client.GetAsync("/Account/Login");
                string html = await login.Content.ReadAsStringAsync();
                var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
                Assert(login.StatusCode == HttpStatusCode.OK && token.Success, "Login form is missing.");
                using var signedIn = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
                { ["UserName"] = account.UserName, ["Password"] = password, ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value) }));
                Assert(signedIn.StatusCode == HttpStatusCode.Redirect && signedIn.Headers.Location?.OriginalString == "/", "Real QA login failed.");
                var principal = await service.PrincipalAsync(account, default) ?? throw new Exception("Active account rejected.");
                foreach (var (path, allowed) in new[]
                {
                    ("/", true), ("/Products", Access.Can(principal, Access.CatalogRead)),
                    ("/Inventory", Access.Can(principal, Access.WarehouseRead)), ("/Administration", principal.IsInRole(Access.Admin))
                })
                {
                    await AssertRouteAsync(client, path, allowed);
                    Pass("real-login-http-role-boundary");
                }
                foreach (int warehouseId in warehouseIds)
                {
                    await AssertRouteAsync(client, $"/Sales?warehouseId={warehouseId}",
                        Access.Can(principal, Access.SalesRead) && Access.CanAccess(principal, warehouseId));
                    Pass("real-login-http-warehouse-boundary");
                }
                if (principal.IsInRole(Access.Admin))
                    foreach (string path in new[] { "/Purchases/Details/1", "/Imports/Details/1", "/Exports/Details/2", "/Transfers/Details/1",
                        "/Counts/Details/1", "/Returns/Details?kind=customer&id=1", "/Returns/Details?kind=supplier&id=1",
                        "/Inventory/LotExpiry", "/Inventory/LotCard?warehouseId=1&locationId=1&productId=1&lotId=1",
                        "/Inventory/Turnover?from=2026-11-01&to=2026-12-07" })
                    {
                        await AssertRouteAsync(client, path, true);
                        Pass("real-controller-sql-read-path");
                    }
            }
        }
        Console.WriteLine($"ARCHITECTURE-COMPLETE checks={checks} baseline={baseline} decimalWarnings={warnings.Count(w => w.Contains("30000"))}; read-only SQL, no fixtures or schema writes.");
        return 0;
    }

    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static async Task AssertRouteAsync(HttpClient client, string path, bool allowed)
    {
        using var response = await client.GetAsync(path);
        if (allowed) Assert(response.StatusCode == HttpStatusCode.OK, $"Expected HTTP 200 for {path}; got {(int)response.StatusCode}.");
        else
        {
            Assert(response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location?.OriginalString.Contains("/Account/Denied", StringComparison.Ordinal) == true,
                $"Expected a forbidden redirect for {path}; got {(int)response.StatusCode}.");
            using var denied = await client.GetAsync(response.Headers.Location);
            Assert(denied.StatusCode == HttpStatusCode.Forbidden, "Forbidden destination must return HTTP 403.");
        }
    }
    private static string[] Claims(ClaimsPrincipal? principal) => principal?.Claims
        .Select(c => c.Type + "=" + c.Value).Order(StringComparer.Ordinal).ToArray() ?? [];
    private static WarehouseUser Copy(WarehouseUser account) => new()
    { UserId = account.UserId, UserName = account.UserName, PasswordHash = account.PasswordHash, EmployeeId = account.EmployeeId, IsActive = account.IsActive };
    private static CookieValidatePrincipalContext Context(ClaimsPrincipal principal) => new(new DefaultHttpContext(),
        new AuthenticationScheme(CookieAuthenticationDefaults.AuthenticationScheme, null, typeof(CookieAuthenticationHandler)),
        new CookieAuthenticationOptions(), new AuthenticationTicket(principal, CookieAuthenticationDefaults.AuthenticationScheme));

    // Preserved pre-refactor algorithm is the behavioral oracle, including the empty-role
    // Admin and the active employee with no warehouse assignments in the real QA data.
    private static async Task<ClaimsPrincipal?> LegacyPrincipalAsync(WarehouseDbContext db, WarehouseUser account)
    {
        if (!account.IsActive || account.EmployeeId is int id && !await db.Employees.AnyAsync(e => e.EmployeeId == id && e.IsActive)) return null;
        var roles = db.UserRoles.Where(r => r.UserId == account.UserId);
        var names = await (from link in roles join role in db.Roles on link.RoleId equals role.RoleId select role.RoleName).ToListAsync();
        var permissions = await (from link in roles join grant in db.RolePermissions on link.RoleId equals grant.RoleId
            join permission in db.Permissions on grant.PermissionId equals permission.PermissionId select permission.PermissionCode).Distinct().ToListAsync();
        List<Claim> claims = [new(ClaimTypes.NameIdentifier, Access.InvariantId(account.UserId)),new(ClaimTypes.Name, account.UserName),
            new("password_version", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account.PasswordHash))))];
        claims.AddRange(names.Select(n => new Claim(ClaimTypes.Role, n)));
        claims.AddRange(permissions.Select(p => new Claim(Access.PermissionClaim, p)));
        if (account.EmployeeId is int employee)
        {
            claims.Add(new Claim(Access.EmployeeClaim, Access.InvariantId(employee)));
            claims.AddRange((await db.WarehouseEmployees.Where(w => w.EmployeeId == employee).Select(w => w.WarehouseId).ToArrayAsync())
                .Select(w => new Claim(Access.WarehouseClaim, Access.InvariantId(w))));
        }
        return new(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }

    private sealed class ReadCounter : DbCommandInterceptor
    {
        public int Reads { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { Reads++; return ValueTask.FromResult(result); }
    }
}
