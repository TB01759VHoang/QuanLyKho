using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;

namespace QuanLyKho.IntegrationTests;

internal static class TransferLotReceiveStatusTests
{
    public static int Run()
    {
        int passed = 0;
        ClaimsPrincipal User(string? employee = "8", string[]? permissions = null, bool authenticated = true, bool admin = false)
        {
            var claims = new List<Claim>();
            if (employee is not null) claims.Add(new(Access.EmployeeClaim, employee));
            claims.AddRange((permissions ?? [Access.WarehouseRead, Access.Receive]).Select(x => new Claim(Access.PermissionClaim, x)));
            if (admin) claims.Add(new(ClaimTypes.Role, Access.Admin));
            return new(new ClaimsIdentity(claims, authenticated ? "status-unit" : null));
        }
        void Check(string name, Action action) { action(); Console.WriteLine($"PASS LOT-RECEIVE-STATUS-{++passed:D2} {name}"); }
        void Deny<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
        void Context(Action<TransferLotReceiveDraftService> action, string catalog = "QuanLyKho_Integration_Lots_Status_Unit")
        {
            using var db = new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer("Server=invalid-status-unit;Database=" + catalog + ";Integrated Security=True;TrustServerCertificate=True").Options);
            action(new(db)); if (db.Database.GetDbConnection().State != ConnectionState.Closed) throw new Exception("Status guard opened SQL.");
        }
        void Query(TransferLotReceiveDraftService s, ClaimsPrincipal user, Guid? request = null, int id = 7) => s.GetStatusAsync(user, request ?? Guid.NewGuid(), id, default).GetAwaiter().GetResult();
        Check("anonymous-status-never-opens-SQL", () => Context(s => Deny<UnauthorizedAccessException>(() => Query(s, User(authenticated: false)))));
        Check("status-needs-read-and-receive-or-post-transfer", () => {
            foreach (var permissions in new string[][] { [], [Access.WarehouseRead], [Access.Receive], [Access.WarehouseRead, Access.Transfer], [Access.WarehouseRead, Access.Export] })
                Context(s => Deny<UnauthorizedAccessException>(() => Query(s, User(permissions: permissions))));
        });
        Check("status-rejects-invalid-employee-even-for-admin", () => {
            foreach (string? employee in new[] { null, "", "0", "-1", "8.0" }) foreach (bool admin in new[] { false, true })
                Context(s => Deny<UnauthorizedAccessException>(() => Query(s, User(employee, admin: admin))));
        });
        Check("status-cannot-query-demo-main-or-near-prefix-catalogs", () => {
            foreach (string catalog in new[] { "QuanLyKho", "QuanLyKho_Integration_Demo", "QuanLyKho_Integration_LotsX_Test" }) foreach (bool admin in new[] { false, true })
                Context(s => Deny<InvalidOperationException>(() => Query(s, User(admin: admin))), catalog);
        });
        Check("status-empty-request-stops-before-SQL", () => Context(s => Deny<TransferLotValidationException>(() => Query(s, User(), Guid.Empty))));
        Check("status-invalid-document-stops-before-SQL", () => {
            foreach (int id in new[] { 0, -1 }) Context(s => Deny<TransferLotValidationException>(() => Query(s, User(), id: id)));
        });
        Check("status-null-principal-stops-before-SQL", () => Context(s => Deny<ArgumentNullException>(() => Query(s, null!))));
        Check("production-http-workflow-delegates-status-to-real-service-guard", () => Context(s => Deny<UnauthorizedAccessException>(() =>
            new TransferLotReceiveHttpWorkflow(s).GetStatusAsync(User(authenticated: false), 7, Guid.NewGuid(), default).GetAwaiter().GetResult())));
        Console.WriteLine($"Receipt status access guards: {passed}/{passed}. No SQL status, audit, transaction, membership or mutation claim.");
        return passed;
    }
}
