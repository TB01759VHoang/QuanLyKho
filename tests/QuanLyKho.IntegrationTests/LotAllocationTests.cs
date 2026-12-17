using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class LotAllocationTests
{
    public static int Run()
    {
        int passed = 0;
        void Check(string name, Action test) { test(); Console.WriteLine($"PASS {name}"); passed++; }
        void Assert(bool condition) { if (!condition) throw new Exception("Lot assertion failed."); }
        void Reject<T>(Action action) where T : Exception
        { try { action(); } catch (T) { return; } throw new Exception($"Expected {typeof(T).Name}."); }
        var today = new DateOnly(2026, 11, 26);
        var time = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        LotCandidate Lot(int id, decimal amount, int days = 5) => new(id, 1, 1, 1, amount, today.AddDays(days), time);
        LotCandidate[] fixture = [Lot(1, 10), Lot(2, 8, 10), Lot(3, 4, -1),
            Lot(4, 4) with { IsQuarantine = true }, Lot(5, 2) with { IsVerified = false }];
        Check("T09-FEFO-excludes-expired-quarantine-unverified", () => {
            var plan = LotAllocator.Plan(fixture, 1, 1, 12, today, true);
            Assert(fixture.Sum(x => x.Available) == 28 && plan.Eligible == 18);
            Assert(plan.Picks.Count == 2 && plan.Picks[0].Quantity == 10 && plan.Picks[1].Quantity == 2);
            Assert(plan.Eligible - plan.Picks.Sum(x => x.Quantity) == 6);
        });
        Check("Expiry-inclusive-at-warehouse-local-date", () =>
            Assert(LotAllocator.Plan([Lot(1, 1, 0)], 1, 1, 1, today, true).Eligible == 1));
        Check("Expiry-changes-before-posting-needs-revalidation", () => {
            var proposal = LotAllocator.Plan([Lot(1, 1, 0)], 1, 1, 1, today, true);
            Assert(proposal.Picks.Count == 1);
            Reject<InvalidOperationException>(() => LotAllocator.Plan([Lot(1, 1, 0)], 1, 1, 1, today.AddDays(1), true));
        });
        Check("Other-warehouse-and-SKU-cannot-fill-shortage", () =>
            Reject<InvalidOperationException>(() => LotAllocator.Plan([Lot(1, 50) with { WarehouseId = 2 }, Lot(2, 50) with { ProductId = 2 }], 1, 1, 1, today, true)));
        Check("Held-by-other-orders-preserved", () => {
            Assert(LotAllocator.Plan([Lot(1, 10)], 1, 1, 2, today, true, 8).Picks.Sum(x => x.Quantity) == 2);
            Reject<InvalidOperationException>(() => LotAllocator.Plan([Lot(1, 10)], 1, 1, 3, today, true, 8));
        });
        Check("Missing-expiry-blocked-when-required", () =>
            Reject<InvalidOperationException>(() => LotAllocator.Plan([Lot(1, 10) with { ExpiryDate = null }], 1, 1, 1, today, true)));
        Check("FIFO-without-expiry-still-excludes-expired", () => {
            var plan = LotAllocator.Plan([Lot(1, 9, -1), Lot(2, 2) with { ExpiryDate = null, ReceivedAt = time.AddDays(-1) }, Lot(3, 5)], 1, 1, 3, today, false);
            Assert(plan.Picks[0].LotId == 2 && plan.Picks[0].Quantity == 2 && plan.Picks[1].Quantity == 1);
        });
        Check("Stable-ties-independent-of-input-order", () => {
            var a = LotAllocator.Plan([Lot(2, 5), Lot(1, 5)], 1, 1, 1, today, true);
            var b = LotAllocator.Plan([Lot(1, 5), Lot(2, 5)], 1, 1, 1, today, true);
            Assert(a.Picks.SequenceEqual(b.Picks) && a.Picks[0].LotId == 1);
        });
        Check("Decimal-base-units-conserved", () => {
            var plan = LotAllocator.Plan([Lot(1, 0.05m), Lot(2, 0.15m)], 1, 1, 0.11m, today, true);
            Assert(plan.Picks.Sum(x => x.Quantity) == 0.11m && plan.Picks[1].Quantity == 0.06m);
        });
        Check("Reject-invalid-requested-quantities", () => {
            foreach (decimal q in new[] { 0m, -1m, .001m, 10000000000000000m })
                Reject<ArgumentOutOfRangeException>(() => LotAllocator.Plan(fixture, 1, 1, q, today, true));
        });
        Check("Reject-duplicate-lot-location", () => Reject<ArgumentException>(() =>
            LotAllocator.Plan([Lot(1, 5), Lot(1, 5)], 1, 1, 6, today, true)));
        Check("Same-lot-in-two-locations-keeps-identity", () => {
            var plan = LotAllocator.Plan([Lot(1, 5), Lot(1, 5) with { LocationId = 2 }], 1, 1, 6, today, true);
            Assert(plan.Picks.Count == 2 && plan.Picks[1].LocationId == 2);
        });
        Check("Inactive-lots-excluded", () => Reject<InvalidOperationException>(() =>
            LotAllocator.Plan([Lot(1, 50) with { IsActive = false }], 1, 1, 1, today, true)));
        Check("Invalid-held-and-candidate-quantities-rejected", () => {
            Reject<ArgumentOutOfRangeException>(() => LotAllocator.Plan(fixture, 1, 1, 1, today, true, -1));
            Reject<ArgumentException>(() => LotAllocator.Plan([Lot(1, -.01m)], 1, 1, 1, today, true));
            Reject<ArgumentException>(() => LotAllocator.Plan([Lot(1, .001m)], 1, 1, 1, today, true));
        });
        Console.WriteLine($"Lot domain tests: {passed}/{passed}. No database or HTTP claims.");
        return 0;
    }
}
