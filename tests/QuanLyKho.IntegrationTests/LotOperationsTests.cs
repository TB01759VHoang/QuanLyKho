using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class LotOperationsTests
{
    public static int Run()
    {
        int passed = 0;
        void Check(string name, Action action)
        {
            action();
            Console.WriteLine($"PASS LOT-OPERATIONS-{++passed:D2} {name}");
        }
        void Reject(Action action)
        {
            try { action(); }
            catch (LotOperationsValidationException) { return; }
            throw new Exception("Expected lot-operations validation failure.");
        }

        Check("label-payload-is-deterministic-and-checksummed", () =>
        {
            var input = new LotLabelInput("SKU-01", "Sản phẩm", "LOT-A", new(2026, 1, 1), new(2027, 1, 1), 1.25m, "K01", "A01");
            var first = LotOperationsPlanner.CreateLabel(input);
            var second = LotOperationsPlanner.CreateLabel(input);
            if (first.BarcodeValue != second.BarcodeValue || !first.BarcodeValue.StartsWith("LOT|SKU-01|LOT-A|", StringComparison.Ordinal)
                || first.BarcodeValue.Split('|').Length != 9) throw new Exception("Label payload is not stable.");
        });
        Check("label-rejects-unsafe-or-invalid-values", () =>
        {
            Reject(() => LotOperationsPlanner.CreateLabel(new("SKU|1", "P", "L", null, null, 1m, "W", "A")));
            Reject(() => LotOperationsPlanner.CreateLabel(new("SKU", "P", "L", new(2027, 1, 1), new(2026, 1, 1), 1m, "W", "A")));
            Reject(() => LotOperationsPlanner.CreateLabel(new("SKU", "P", "L", null, null, 0m, "W", "A")));
        });
        Check("expiry-filters-zero-expired-and-outside-window", () =>
        {
            var rows = LotOperationsPlanner.FindExpiring([
                new(1, "W", 2, "A", 1, "SKU-A", "P", 3, "L1", 2m, new(2026, 12, 5), false),
                new(1, "W", 2, "A", 1, "SKU-A", "P", 4, "L2", 0m, new(2026, 12, 4), false),
                new(1, "W", 2, "A", 1, "SKU-A", "P", 5, "L3", 2m, new(2026, 11, 30), false),
                new(1, "W", 2, "A", 1, "SKU-A", "P", 6, "L4", 2m, new(2027, 1, 20), false)
            ], new(2026, 12, 1), 7);
            if (rows.Count != 1 || rows[0].LotCode != "L1" || rows[0].DaysRemaining != 4) throw new Exception("Expiry filtering is incorrect.");
        });
        Check("expiry-sorting-is-date-product-lot-location", () =>
        {
            var rows = LotOperationsPlanner.FindExpiring([
                new(1, "W", 3, "B", 2, "SKU-B", "P2", 2, "Z", 1m, new(2026, 12, 3), false),
                new(1, "W", 2, "A", 1, "SKU-A", "P1", 1, "A", 1m, new(2026, 12, 3), false)
            ], new(2026, 12, 1), 5);
            if (rows[0].ProductCode != "SKU-A" || rows[1].ProductCode != "SKU-B") throw new Exception("Expiry ordering is unstable.");
        });
        Check("turnover-excludes-internal-transfer", () =>
        {
            var result = LotOperationsPlanner.CalculateTurnover([
                new(1, "A", "A", "EXPORT", -5m, new(2026, 12, 2, 10, 0, 0)),
                new(1, "A", "A", "TRANSFER_OUT", -100m, new(2026, 12, 2, 11, 0, 0)),
                new(1, "A", "A", "TRANSFER_IN", 100m, new(2026, 12, 2, 12, 0, 0))
            ], new Dictionary<int, decimal> { [1] = 10m }, new Dictionary<int, decimal> { [1] = 5m }, new(2026, 12, 1), new(2026, 12, 2));
            if (result.Count != 1 || result[0].OutboundQuantity != 5m || result[0].AverageStock != 7.5m) throw new Exception("Turnover classification is incorrect.");
        });
        Check("turnover-orders-by-rate-and-keeps-zero-denominator-safe", () =>
        {
            var result = LotOperationsPlanner.CalculateTurnover([
                new(1, "A", "A", "EXPORT", -2m, new(2026, 12, 1)),
                new(2, "B", "B", "EXPORT", -1m, new(2026, 12, 1))
            ], new Dictionary<int, decimal> { [1] = 2m, [2] = 0m }, new Dictionary<int, decimal> { [1] = 2m, [2] = 0m }, new(2026, 12, 1), new(2026, 12, 1));
            if (result[0].ProductId != 1 || result[1].Turnover != 0m) throw new Exception("Turnover ordering or zero handling is incorrect.");
        });
        Check("turnover-rejects-reversed-date-range", () => Reject(() => LotOperationsPlanner.CalculateTurnover([], new Dictionary<int, decimal>(), new Dictionary<int, decimal>(), new(2026, 12, 2), new(2026, 12, 1))));
        Check("lot-card-orders-events-and-keeps-running-balance", () =>
        {
            var rows = LotOperationsPlanner.BuildLotCard([
                new(2, "EXPORT", new(2026, 12, 2, 10, 0, 0), -2m, "B"),
                new(1, "IMPORT", new(2026, 12, 1, 10, 0, 0), 5m, "A")
            ], 0m);
            if (rows.Count != 2 || rows[0].PostingId != 1 || rows[0].RunningQuantity != 5m || rows[1].RunningQuantity != 3m)
                throw new Exception("Lot card running balance is incorrect.");
        });
        Console.WriteLine($"Lot operations planner tests: {passed}/{passed}. No SQL, printer, scanner or browser claims.");
        return 0;
    }
}
