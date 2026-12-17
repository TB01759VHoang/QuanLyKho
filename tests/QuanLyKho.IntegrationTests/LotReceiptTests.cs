using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class LotReceiptTests
{
    public static int Run()
    {
        int passed = 0;
        var mfg = new DateOnly(2026, 1, 1);
        var exp = new DateOnly(2027, 1, 1);
        LotReceiptLocation[] locations = [new(10, 1, false), new(11, 1, true), new(20, 2, true), new(12, 1, false, false)];
        var source = new LotReceiptSource(100, 1, 5, 10, 10, 10, 0, null, 5, 125000, true);
        LotReceiptInput Row(string code, decimal good, decimal bad = 0, int id = 100) => new(id, code, mfg, exp, good, bad);
        LotReceiptPlan Plan(LotReceiptInput[] rows, LotReceiptSource[]? sources = null,
            LotReceiptIdentity[]? catalog = null, LotReceiptLocation[]? places = null) =>
            LotReceiptPlanner.Plan(1, 99, sources ?? [source], rows, places ?? locations, catalog ?? []);
        void Check(string name, Action test) { test(); Console.WriteLine($"PASS LOT-RECEIPT-{++passed:D2} {name}"); }
        void Assert(bool value) { if (!value) throw new Exception("Lot receipt assertion failed."); }
        void Reject(string code, Action action, int? line = 100)
        {
            try { action(); }
            catch (LotReceiptValidationException error) when (error.Code == code && error.ImportDetailId == line) { return; }
            throw new Exception($"Expected lot receipt error {code} on line {line}.");
        }

        Check("T03-proposal-two-boxes-five-base-units-A6-B4", () =>
        {
            var result = Plan([Row("A", 6), Row("B", 4)]);
            var line = result.Lines.Single();
            Assert(result.WarehouseId == 1 && result.ImportCheckId == 99 && line.BaseQuantity == 10);
            Assert(line.Allocations.Count == 2 && line.Allocations[0].GoodBaseQuantity == 6 && line.Allocations[1].GoodBaseQuantity == 4);
            Assert(line.ReceivingFactor == 5 && line.ApprovedUnitPrice == 125000 && source.ApprovedUnitPrice == 125000);
        });
        Check("Receiving-unit-input-uses-approved-factor-exactly-once", () =>
        {
            var line = Plan([Row("A", 1.2m) with { QuantityBasis = LotReceiptQuantityBasis.ReceivingUnit },
                Row("B", .8m) with { QuantityBasis = LotReceiptQuantityBasis.ReceivingUnit }]).Lines.Single();
            Assert(line.Allocations.Sum(row => row.GoodBaseQuantity) == 10 && line.Allocations[0].GoodBaseQuantity == 6);
        });
        Check("T04-proposal-96-good-4-bad-goes-only-to-quarantine", () =>
        {
            var line = Plan([Row("A", 60, 2), Row("B", 36, 2)],
                [source with { BaseQuantity = 100, GoodBaseQuantity = 96, BadBaseQuantity = 4, QuarantineLocationId = 11 }]).Lines.Single();
            Assert(line.Allocations.Sum(row => row.GoodBaseQuantity) == 96 && line.Allocations.Sum(row => row.BadBaseQuantity) == 4);
            Assert(line.Allocations.All(row => row.GoodLocationId == 10 && row.QuarantineLocationId == 11));
        });
        Check("Same-physical-total-cannot-hide-wrong-quality-total", () =>
            Reject("QUALITY_TOTAL", () => Plan([Row("A", 95, 5)],
                [source with { BaseQuantity = 100, GoodBaseQuantity = 96, BadBaseQuantity = 4, QuarantineLocationId = 11 }])));
        Check("One-underfilled-line-cannot-offset-another-overfilled-line", () =>
            Reject("QUALITY_TOTAL", () => Plan([Row("A", 9), Row("A", 11, id: 101)], [source, source with { ImportDetailId = 101 }])));
        Check("Missing-tracked-source-line-rejected", () =>
            Reject("MISSING_LINE", () => Plan([Row("A", 10)], [source, source with { ImportDetailId = 101 }]), 101));
        Check("Foreign-detail-rejected", () => Reject("FOREIGN_LINE", () => Plan([Row("A", 10, id: 999)]), 999));
        Check("Foreign-warehouse-source-rejected", () => Reject("SOURCE", () => Plan([Row("A", 10)], [source with { WarehouseId = 2 }])));
        Check("Duplicate-source-id-rejected", () => Reject("SOURCE", () => Plan([Row("A", 10)], [source, source])));
        Check("Duplicate-lot-entry-rejected-after-trimming", () => Reject("DUPLICATE_LOT", () => Plan([Row("A", 6), Row(" A ", 4)])));
        Check("Lot-code-whitespace-trimmed-without-mutating-input", () =>
        {
            var row = Row(" A ", 10);
            Assert(Plan([row]).Lines.Single().Allocations.Single().LotCode == "A" && row.LotCode == " A ");
        });
        Check("Blank-long-control-and-reserved-lot-codes-rejected", () =>
        {
            foreach (string code in new[] { "", " ", new string('x', 81), "A\nB", "__UNVERIFIED__", "__unverified__" })
                Reject("LOT_CODE", () => Plan([Row(code, 10)]));
        });
        Check("Missing-required-expiry-rejected", () => Reject("DATES", () => Plan([Row("A", 10) with { ExpiryDate = null }])));
        Check("Manufacture-after-expiry-rejected", () => Reject("DATES", () => Plan([Row("A", 10) with { ManufactureDate = exp.AddDays(1) }])));
        Check("Optional-expiry-can-be-null", () =>
            Assert(Plan([Row("A", 10) with { ManufactureDate = null, ExpiryDate = null }], [source with { ExpiryRequired = false }])
                .Lines.Single().Allocations.Single().ExpiryDate is null));
        Check("Existing-lot-id-reused-with-identical-metadata", () =>
            Assert(Plan([Row("A", 10)], catalog: [new(77, 5, "A", mfg, exp)]).Lines.Single().Allocations.Single().ExistingLotId == 77));
        Check("Existing-lot-metadata-cannot-be-overwritten", () => Reject("LOT_METADATA", () =>
            Plan([Row("A", 10)], catalog: [new(77, 5, "A", mfg, exp.AddDays(1))])));
        Check("Case-variant-cannot-silently-reidentify-existing-lot", () => Reject("LOT_METADATA", () =>
            Plan([Row("a", 10)], catalog: [new(77, 5, "A", mfg, exp)])));
        Check("New-lot-metadata-must-match-across-receipt-lines", () => Reject("LOT_METADATA", () =>
            Plan([Row("A", 10), Row("A", 10, id: 101) with { ManufactureDate = mfg.AddDays(1) }],
                [source, source with { ImportDetailId = 101 }]), 101));
        Check("Same-lot-on-separate-lines-keeps-one-existing-identity", () =>
            Assert(Plan([Row("A", 10), Row("A", 10, id: 101)], [source, source with { ImportDetailId = 101 }], [new(77, 5, "A", mfg, exp)])
                .Lines.All(line => line.Allocations.Single().ExistingLotId == 77)));
        Check("Same-code-on-different-SKUs-is-independent", () =>
        {
            var result = Plan([Row("A", 10), Row("A", 10, id: 101) with { ExpiryDate = exp.AddDays(1) }],
                [source, source with { ImportDetailId = 101, ProductId = 6 }], [new(77, 5, "A", mfg, exp)]);
            Assert(result.Lines[0].Allocations.Single().ExistingLotId == 77 && result.Lines[1].Allocations.Single().ExistingLotId is null);
        });
        Check("Quarantine-location-from-another-warehouse-rejected", () => Reject("LOCATION", () =>
            Plan([Row("A", 9, 1)], [source with { GoodBaseQuantity = 9, BadBaseQuantity = 1, QuarantineLocationId = 20 }])));
        Check("Inactive-or-ordinary-bad-goods-destination-rejected", () =>
        {
            foreach (int location in new[] { 10, 12 }) Reject("LOCATION", () => Plan([Row("A", 9, 1)],
                [source with { GoodBaseQuantity = 9, BadBaseQuantity = 1, QuarantineLocationId = location }]));
        });
        Check("Good-location-cannot-be-quarantine", () => Reject("LOCATION", () => Plan([Row("A", 10)], [source with { GoodLocationId = 11 }])));
        Check("All-bad-receipt-preserves-base-quantity", () =>
        {
            var allocation = Plan([Row("A", 0, 10)], [source with { GoodBaseQuantity = 0, BadBaseQuantity = 10, QuarantineLocationId = 11 }])
                .Lines.Single().Allocations.Single();
            Assert(allocation.GoodBaseQuantity == 0 && allocation.BadBaseQuantity == 10 && allocation.QuarantineLocationId == 11);
        });
        Check("Zero-negative-excess-precision-and-overflow-input-rejected", () =>
        {
            foreach (decimal q in new[] { 0m, -1m, .001m, 10000000000000000m })
                Reject("QUANTITY", () => Plan([Row("A", q)]));
        });
        Check("Conversion-rejects-unrepresentable-fraction-without-rounding", () => Reject("CONVERSION", () =>
            Plan([Row("A", .01m) with { QuantityBasis = LotReceiptQuantityBasis.ReceivingUnit }], [source with { ReceivingFactor = .3333m }])));
        Check("Conversion-rejects-base-decimal-overflow", () => Reject("CONVERSION", () =>
            Plan([Row("A", 9999999999999999.99m) with { QuantityBasis = LotReceiptQuantityBasis.ReceivingUnit }])));
        Check("Fractional-factor-that-is-exact-is-accepted", () =>
            Assert(Plan([Row("A", 4) with { QuantityBasis = LotReceiptQuantityBasis.ReceivingUnit }], [source with { ReceivingFactor = 2.5m }])
                .Lines.Single().Allocations.Single().GoodBaseQuantity == 10));
        Check("Invalid-approved-factor-and-source-snapshot-rejected", () =>
        {
            foreach (decimal factor in new[] { 0m, -1m, .00001m, 100000000m })
                Reject("SOURCE_AMOUNT", () => Plan([Row("A", 10)], [source with { ReceivingFactor = factor }]));
            Reject("SOURCE_AMOUNT", () => Plan([Row("A", 10)], [source with { GoodBaseQuantity = 9 }]));
            Reject("SOURCE_AMOUNT", () => Plan([Row("A", 10)], [source with { ApprovedUnitPrice = -1 }]));
        });
        Check("Invalid-quantity-basis-rejected", () => Reject("QUANTITY", () =>
            Plan([Row("A", 10) with { QuantityBasis = (LotReceiptQuantityBasis)999 }])));
        Check("Zero-price-approved-order-is-preserved", () =>
            Assert(Plan([Row("A", 10)], [source with { ApprovedUnitPrice = 0 }]).Lines.Single().ApprovedUnitPrice == 0));
        Check("Stable-plan-independent-of-input-order", () =>
        {
            var a = Plan([Row("B", 4), Row("A", 6)]).Lines.Single();
            var b = Plan([Row("A", 6), Row("B", 4)]).Lines.Single();
            Assert(a.Allocations.SequenceEqual(b.Allocations));
        });
        Check("Plan-collections-cannot-be-mutated", () =>
        {
            var plan = Plan([Row("A", 10)]);
            Assert(((IList<LotReceiptLinePlan>)plan.Lines).IsReadOnly);
            Assert(((IList<LotReceiptAllocation>)plan.Lines[0].Allocations).IsReadOnly);
        });
        Check("Invalid-or-missing-context-rejected", () =>
        {
            Reject("CONTEXT", () => LotReceiptPlanner.Plan(0, 99, [source], [Row("A", 10)], locations, []), null);
            Reject("CONTEXT", () => LotReceiptPlanner.Plan(1, 0, [source], [Row("A", 10)], locations, []), null);
            Reject("LINE_COUNT", () => Plan([]), null);
            Reject("LINE_COUNT", () => Plan([Row("A", 10)], []), null);
            Reject("LINE_COUNT", () => Plan(Enumerable.Repeat(Row("A", 10), 501).ToArray()), null);
        });
        Check("Ambiguous-lot-catalog-or-location-directory-rejected", () =>
        {
            Reject("LOT_CATALOG", () => Plan([Row("A", 10)], catalog: [new(77, 5, "A", mfg, exp), new(78, 5, "a", mfg, exp)]), null);
            Reject("LOCATION", () => Plan([Row("A", 10)], places: [locations[0], locations[0]]), null);
        });
        Check("Whole-receipt-fails-if-later-lot-is-invalid", () =>
        {
            LotReceiptInput[] rows = [Row("A", 6), Row("B", 4) with { ManufactureDate = exp.AddDays(1) }];
            Reject("DATES", () => Plan(rows));
            Assert(rows[0].GoodQuantity == 6 && source.BaseQuantity == 10);
        });
        LotReceiptSources Snapshot(ReceiptFixture data) => LotReceiptSourceFactory.Create(data.Receipt, data.Order,
            data.Details, data.OrderLines, data.Checks, data.Quality, data.Policies);
        Check("Server-snapshot-builds-factor-price-and-latest-inspection", () =>
        {
            var snapshot = Snapshot(new());
            Assert(snapshot.ImportCheckId == 99 && snapshot.Lines.Single().ReceivingFactor == 5
                && snapshot.Lines.Single().ApprovedUnitPrice == 125000);
            var result = LotReceiptPlanner.Plan(1, snapshot.ImportCheckId, snapshot.Lines,
                [Row("A", 6), Row("B", 4)], locations, []);
            Assert(result.Lines.Single().BaseQuantity == 10 && result.Lines.Single().ApprovedUnitPrice == 125000);
        });
        Check("Server-snapshot-rejects-posted-receipt", () =>
        {
            var data = new ReceiptFixture(); data.Receipt.Status = "POSTED";
            Reject("DOCUMENT", () => Snapshot(data), null);
        });
        Check("Server-snapshot-rejects-unapproved-order", () =>
        {
            var data = new ReceiptFixture(); data.Order.Status = "NEW";
            Reject("DOCUMENT", () => Snapshot(data), null);
        });
        Check("Server-snapshot-rejects-foreign-warehouse-or-supplier", () =>
        {
            var data = new ReceiptFixture(); data.Order.WarehouseId = 2;
            Reject("DOCUMENT", () => Snapshot(data), null);
            data = new ReceiptFixture(); data.Order.SupplierId = 2;
            Reject("DOCUMENT", () => Snapshot(data), null);
        });
        Check("Server-snapshot-rejects-changed-approved-price-or-SKU", () =>
        {
            var data = new ReceiptFixture(); data.OrderLines[0].UnitPrice++;
            Reject("ORDER_SNAPSHOT", () => Snapshot(data));
            data = new ReceiptFixture(); data.OrderLines[0].ProductId++;
            Reject("ORDER_SNAPSHOT", () => Snapshot(data));
        });
        Check("Server-snapshot-rejects-foreign-or-missing-purchase-line", () =>
        {
            var data = new ReceiptFixture(); data.Details[0].OrderDetailId = 999;
            Reject("ORDER_SNAPSHOT", () => Snapshot(data));
            data = new ReceiptFixture(); data.Details[0].ImportId = 2;
            Reject("ORDER_SNAPSHOT", () => Snapshot(data));
        });
        Check("Server-snapshot-rejects-stale-inspection-data", () =>
        {
            var data = new ReceiptFixture(); data.Checks.Add(new() { ImportCheckId = 100, ImportId = 1 });
            Reject("INSPECTION_SNAPSHOT", () => Snapshot(data));
        });
        Check("Server-snapshot-rejects-missing-or-duplicate-quality-lines", () =>
        {
            var data = new ReceiptFixture(); data.Quality.Clear();
            Reject("INSPECTION_SNAPSHOT", () => Snapshot(data), null);
            data = new ReceiptFixture(); data.Quality.Add(data.Quality[0]);
            Reject("INSPECTION_SNAPSHOT", () => Snapshot(data));
        });
        Check("Server-snapshot-base-unit-order-uses-factor-one", () =>
        {
            var data = new ReceiptFixture(); data.OrderLines[0].UnitFactor = null;
            Assert(Snapshot(data).Lines.Single().ReceivingFactor == 1);
        });
        Check("Untracked-SKU-remains-outside-lot-proposal", () =>
        {
            var data = new ReceiptFixture();
            data.Details.Add(new() { ImportDetailId = 101, ImportId = 1, WarehouseId = 1, ProductId = 6,
                PurchaseOrderId = 10, OrderDetailId = 201, LocationId = 10, Quantity = 5, UnitCost = 1500 });
            data.OrderLines.Add(new() { OrderDetailId = 201, PurchaseOrderId = 10, ProductId = 6, Quantity = 5, UnitPrice = 1500 });
            data.Quality.Add(new() { ImportCheckId = 99, ImportId = 1, ImportDetailId = 101, GoodQuantity = 5 });
            var snapshot = Snapshot(data);
            Assert(snapshot.Lines.Count == 1 && snapshot.Lines.Single().ProductId == 5);
            Reject("FOREIGN_LINE", () => LotReceiptPlanner.Plan(1, 99, snapshot.Lines,
                [Row("A", 10), Row("B", 5, id: 101)], locations, []), 101);
        });
        Check("Server-snapshot-rejects-duplicate-policies", () =>
        {
            var data = new ReceiptFixture(); data.Policies.Add(new(5, false));
            Reject("POLICY_SNAPSHOT", () => Snapshot(data), null);
        });
        Check("Server-snapshot-rejects-scope-with-no-matching-SKU", () =>
        {
            var data = new ReceiptFixture(); data.Policies[0] = new(999, false);
            Reject("POLICY_SNAPSHOT", () => Snapshot(data), null);
        });
        Console.WriteLine($"Lot receipt proposal tests: {passed}/{passed}. No SQL, HTTP, stock posting or T03/T04 acceptance claims.");
        return 0;
    }

    private sealed class ReceiptFixture
    {
        public ImportReceipt Receipt { get; } = new() { ImportId = 1, PurchaseOrderId = 10, WarehouseId = 1, SupplierId = 1, Status = "CHECKING" };
        public PurchaseOrder Order { get; } = new() { PurchaseOrderId = 10, WarehouseId = 1, SupplierId = 1, Status = "APPROVED" };
        public List<ImportDetail> Details { get; } = [new() { ImportDetailId = 100, ImportId = 1, WarehouseId = 1,
            ProductId = 5, PurchaseOrderId = 10, OrderDetailId = 200, LocationId = 10, Quantity = 10, UnitCost = 125000 }];
        public List<PurchaseOrderDetail> OrderLines { get; } = [new() { OrderDetailId = 200, PurchaseOrderId = 10,
            ProductId = 5, Quantity = 2, UnitPrice = 125000, UnitFactor = 5, UnitLabel = "Thùng", TransactionUnitId = 2 }];
        public List<ImportCheck> Checks { get; } = [new() { ImportCheckId = 98, ImportId = 1 }, new() { ImportCheckId = 99, ImportId = 1 }];
        public List<ImportCheckDetail> Quality { get; } = [new() { ImportCheckId = 99, ImportId = 1, ImportDetailId = 100, GoodQuantity = 10 }];
        public List<LotReceiptPolicy> Policies { get; } = [new(5, true)];
    }
}
