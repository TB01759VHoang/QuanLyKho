using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class TransferLotSourcePostingTests
{
    public static int Run()
    {
        int passed = 0;
        void Assert(bool ok) { if (!ok) throw new Exception("Source posting assertion failed"); }
        void Check(string name, Action test) { test(); Console.WriteLine($"PASS LOT-SOURCE-POST-{++passed:D2} {name}"); }
        void Reject(string code, Action test)
        {
            try { test(); } catch (TransferLotValidationException error) when (error.Code == code) { return; }
            throw new Exception("Expected source rejection " + code);
        }
        void Deny<T>(Action test) where T : Exception
        { try { test(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
        ClaimsPrincipal User(string? employee = "8", string[]? permissions = null, bool authenticated = true, bool admin = false)
        {
            var claims = new List<Claim>();
            if (employee is not null) claims.Add(new(Access.EmployeeClaim, employee));
            claims.AddRange((permissions ?? [Access.WarehouseRead, Access.PostTransfer]).Select(x => new Claim(Access.PermissionClaim, x)));
            if (admin) claims.Add(new(ClaimTypes.Role, Access.Admin));
            return new(new ClaimsIdentity(claims, authenticated ? "source-post-unit" : null));
        }
        const string Catalog = "QuanLyKho_Integration_Lots_Source_Unit";
        var now = new DateTimeOffset(2026, 11, 29, 18, 0, 0, TimeSpan.Zero);
        var lot = new LotReceiptIdentity(4, 5, "A", null, new(2026, 12, 31));
        const string Version = "0000000000000001";
        TransferLotDraftPreview Live(bool ship)
        {
            var doc = new TransferLotDocument(7, 1, ship ? 2 : 1, "APPROVED");
            var policy = new WarehouseLotPolicy(1, "SE Asia Standard Time", true, true, true, "synthetic");
            TransferLotLine[] lines = [new(100, 7, 5, 1, 10, doc.ToWarehouseId, 20, 1)];
            TransferLotLocation[] locations = [new(10, 1, false), new(20, doc.ToWarehouseId, false)];
            TransferLotBalance[] balances = [new(lot, 1, 10, 10, Version, now.AddDays(-1))];
            var required = new Dictionary<int, bool> { [5] = true };
            var held = new Dictionary<int, decimal> { [5] = 0 };
            var plan = ship ? TransferLotPlanner.PlanDispatch(doc, policy, now, lines, locations, balances, required, held) : null;
            return new(ship ? TransferLotDraftMode.Ship : TransferLotDraftMode.Move, new('a', 64), new('b', 16), 2,
                new(2026, 11, 30), now, policy, doc, lines, locations, balances, required, held, plan);
        }
        TransferLotDraftInput[] Input = [new(100, 4, 1, Version)];
        TransferLotDraftSeal Seal(TransferLotDraftPreview live) => new(7, TransferLotDraftRequest.Code(live.Mode), 1, live.Document.ToWarehouseId,
            2, 1, 8, live.SourceVersion, TransferLotDraftRequest.Hash(live.Mode, 7, 1, live.SourceVersion, live.PolicyVersion, live.WarehouseDate, Input),
            live.PolicyVersion, live.WarehouseDate, now.UtcDateTime, 1, 1, 1, 1);
        var move = Live(false); var ship = Live(true);
        Check("move-revalidates-current-physical-lot-without-writing", () => TransferLotSourcePostingRules.ValidateLive(Seal(move), move, Input));
        Check("ship-revalidates-current-server-FEFO-plan", () => TransferLotSourcePostingRules.ValidateLive(Seal(ship), ship, Input));
        foreach (var (name, code, changed) in new (string, string, TransferLotDraftPreview)[] {
            ("revision", "STALE_REVISION", ship with { Revision = 3 }),
            ("source", "STALE_SOURCE", ship with { SourceVersion = new('c', 64) }),
            ("policy", "STALE_POLICY", ship with { PolicyVersion = new('c', 16) }),
            ("day", "STALE_DAY", ship with { WarehouseDate = ship.WarehouseDate.AddDays(1) }),
            ("mode", "STALE_SOURCE", ship with { Mode = TransferLotDraftMode.Move }),
            ("warehouse", "STALE_SOURCE", ship with { Document = ship.Document with { ToWarehouseId = 3 } }),
            ("document", "STALE_SOURCE", ship with { Document = ship.Document with { TransferId = 99 } }),
            ("missing-plan", "AUDIT", ship with { DispatchPlan = null }),
            ("source-reallocation", "REALLOCATION", ship with { DispatchPlan = ship.DispatchPlan! with { RequiresSourceReallocation = true } }),
            ("changed-fefo", "STALE_ALLOCATION", ship with { DispatchPlan = ship.DispatchPlan! with { Allocations = [ship.DispatchPlan.Allocations[0] with { Quantity = .5m }] } }) })
            Check("fresh-source-" + name + "-cannot-use-saved-intent", () => Reject(code, () => TransferLotSourcePostingRules.ValidateLive(Seal(ship), changed, Input)));
        Check("source-and-policy-versions-remain-case-insensitive", () => TransferLotSourcePostingRules.ValidateLive(Seal(ship), ship with { SourceVersion = new('A', 64), PolicyVersion = new('B', 16) }, Input));
        Check("move-rechecks-holds-before-quarantining-eligible-stock", () => {
            var blocked = move with { Locations = [new(10, 1, false), new(20, 1, true)], ProtectedHeld = new Dictionary<int, decimal> { [5] = 10 } };
            Deny<TransferLotValidationException>(() => TransferLotSourcePostingRules.ValidateLive(Seal(move), blocked, Input));
        });
        Check("export-authority-only-may-ship-not-move", () => {
            var export = User(permissions: [Access.WarehouseRead, Access.Export]);
            Assert(TransferLotSourcePostingRules.ValidateActor(export, Catalog) == 8);
            TransferLotSourcePostingRules.RequireModeAccess(export, TransferLotDraftMode.Ship);
            Deny<UnauthorizedAccessException>(() => TransferLotSourcePostingRules.RequireModeAccess(export, TransferLotDraftMode.Move));
        });
        Check("transfer-drafting-permission-does-not-authorize-posting", () => Deny<UnauthorizedAccessException>(() => TransferLotSourcePostingRules.ValidateActor(User(permissions: [Access.WarehouseRead, Access.Transfer]), Catalog)));
        Check("unrecognized-mode-is-an-audit-failure", () => {
            Reject("AUDIT", () => TransferLotSourcePostingRules.ReadMode("s"));
            Reject("AUDIT", () => TransferLotSourcePostingRules.RequireModeAccess(User(), (TransferLotDraftMode)9));
        });
        var request = Guid.Parse("65ebfdbb-e6b5-42a2-89a5-455f3ebf2f1c");
        var saved = Seal(ship);
        var native = new TransferLotSourceNativePosting(9007199254740993L, request, 8, 7, true, null, now.UtcDateTime.AddSeconds(1));
        var header = new TransferLotSourceAuditHeader(native.PostingId, 7, request, 1, 2, "S", ship.WarehouseDate, now.UtcDateTime.AddSeconds(1));
        TransferLotDraftAllocationSnapshot[] expected = [new(100, 5, 4, 10, 20, 1, Version, "A", null, lot.ExpiryDate, true, now.AddDays(-1).UtcDateTime, false)];
        var line = new TransferLotSourceAuditLine(9007199254740995L, 7, request, 1, 2, "S", 100, 10, 20, 5, 4, 1, Version, "A", null, lot.ExpiryDate, true, now.AddDays(-1).UtcDateTime, false);
        void Audit(TransferLotSourceNativePosting? n = null, TransferLotSourceAuditHeader? h = null, TransferLotSourceAuditLine? row = null) =>
            TransferLotSourcePostingRules.VerifyPosted(request, saved, n ?? native, h ?? header, expected, [row ?? line]);
        Check("posted-audit-keeps-opaque-bigint-and-original-lot-age", () => Audit());
        foreach (var (name, changed) in new (string, TransferLotSourceNativePosting)[] {
            ("guid", native with { RequestId = Guid.Empty }), ("actor", native with { PostedBy = 9 }),
            ("document", native with { TransferId = 9 }), ("other-document-type", native with { TransferId = null }),
            ("receipt", native with { TransferReceiptId = 1 }), ("mode", native with { IsTransferDispatch = false }),
            ("identity", native with { PostingId = 0 }), ("time", native with { PostedAt = now.UtcDateTime.AddSeconds(-1) }) })
            Check("posted-native-mismatch-" + name, () => Reject("AUDIT", () => Audit(n: changed)));
        foreach (var (name, changed) in new (string, TransferLotSourceAuditHeader)[] {
            ("posting", header with { PostingId = 3 }), ("draft", header with { DraftRequestId = Guid.Empty }),
            ("document", header with { TransferId = 3 }), ("source", header with { FromWarehouseId = 3 }),
            ("destination", header with { ToWarehouseId = 3 }), ("mode", header with { Mode = "M" }),
            ("warehouse-day", header with { WarehouseDate = ship.WarehouseDate.AddDays(-1) }),
            ("validation-time", header with { ValidatedAtUtc = now.UtcDateTime.AddTicks(-1) }) })
            Check("posted-header-mismatch-" + name, () => Reject("AUDIT", () => Audit(h: changed)));
        foreach (var (name, changed) in new (string, TransferLotSourceAuditLine)[] {
            ("origin", line with { ShipmentItemId = 0 }), ("document", line with { TransferId = 2 }),
            ("draft", line with { DraftRequestId = Guid.Empty }), ("warehouse", line with { ToWarehouseId = 3 }),
            ("mode", line with { Mode = "M" }), ("native-line", line with { TransferDetailId = 2 }),
            ("lot", line with { LotId = 2 }), ("sku", line with { ProductId = 2 }),
            ("source-cell", line with { FromLocationId = 2 }), ("destination-cell", line with { ToLocationId = 2 }),
            ("quantity", line with { Quantity = .99m }), ("version", line with { BalanceVersion = "0000000000000002" }),
            ("lot-code", line with { LotCode = "a" }), ("manufacture-date", line with { ManufactureDate = new(2026, 1, 1) }),
            ("expiry", line with { ExpiryDate = null }), ("verified", line with { IsVerified = false }),
            ("age", line with { SourceReceivedAt = null }), ("opening-cohort", line with { IsOpeningCohort = true }) })
            Check("posted-item-mismatch-" + name, () => Reject("AUDIT", () => Audit(row: changed)));
        Check("missing-header-or-items-cannot-prove-success", () => {
            Reject("AUDIT", () => TransferLotSourcePostingRules.VerifyPosted(request, saved, native, null, expected, [line]));
            Reject("AUDIT", () => TransferLotSourcePostingRules.VerifyPosted(request, saved, native, header, expected, []));
        });
        Check("duplicate-item-or-extra-item-cannot-prove-success", () => Reject("AUDIT", () => TransferLotSourcePostingRules.VerifyPosted(request, saved, native, header, expected, [line, line])));
        Check("native-datetime-millisecond-rounding-does-not-fabricate-a-future-source", () => Audit(n: native with { PostedAt = now.UtcDateTime.AddTicks(-1000) }));
        void Context(Action<TransferLotDraftService> test, string catalog = Catalog)
        {
            using var db = new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer("Server=invalid-source-unit;Database=" + catalog + ";Integrated Security=True;TrustServerCertificate=True").Options);
            test(new(db)); Assert(db.Database.GetDbConnection().State == ConnectionState.Closed);
        }
        foreach (bool status in new[] { false, true })
        {
            void Call(TransferLotDraftService service, ClaimsPrincipal user, Guid? id = null, int transfer = 7)
            { if (status) service.GetStatusAsync(user, id ?? request, transfer, default).GetAwaiter().GetResult(); else service.PostAsync(user, id ?? request, transfer, default).GetAwaiter().GetResult(); }
            string prefix = status ? "status-" : "post-";
            Check(prefix + "anonymous-cannot-open-SQL", () => Context(s => Deny<UnauthorizedAccessException>(() => Call(s, User(authenticated: false)))));
            Check(prefix + "missing-employee-even-admin-cannot-open-SQL", () => {
                foreach (string? employee in new[] { null, "0", "-1", "8.0", "+8", " 8" })
                    Context(s => Deny<UnauthorizedAccessException>(() => Call(s, User(employee, admin: true))));
            });
            Check(prefix + "needs-read-and-source-posting-permission", () => {
                foreach (string[] perms in new string[][] { [], [Access.WarehouseRead], [Access.Export], [Access.WarehouseRead, Access.Receive], [Access.WarehouseRead, Access.Transfer] })
                    Context(s => Deny<UnauthorizedAccessException>(() => Call(s, User(permissions: perms))));
            });
            Check(prefix + "strict-catalog-does-not-open-SQL", () => {
                foreach (string catalog in new[] { "QuanLyKho", "QuanLyKho_Integration_Demo", "QuanLyKho_Integration_Lots_", "QuanLyKho_Integration_Lots_Test-X", "xQuanLyKho_Integration_Lots_Test" })
                    Context(s => Deny<InvalidOperationException>(() => Call(s, User())), catalog);
            });
            Check(prefix + "invalid-request-stops-before-SQL", () => Context(s => Reject("REQUEST", () => Call(s, User(), Guid.Empty))));
            Check(prefix + "invalid-document-stops-before-SQL", () => Context(s => Reject("REQUEST", () => Call(s, User(), transfer: 0))));
            Check(prefix + "null-principal-stops-before-SQL", () => Context(s => Deny<ArgumentNullException>(() => Call(s, null!))));
        }
        Console.WriteLine($"Source posting rules/guards: {passed}/{passed}. No SQL, real transaction, role, concurrency or HTTP claim.");
        return passed;
    }
}
