using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed class LotReceiptValidationException(string code, int? importDetailId, string message)
    : ArgumentException(message)
{
    public string Code { get; } = code;
    public int? ImportDetailId { get; } = importDetailId;
}

/// <summary>
/// Validates a complete proposal for tracked receipt lines. Callers must load these snapshots
/// on the server, authorize the warehouse, and revalidate them inside the posting transaction.
/// This class neither trusts a client-supplied factor/price nor changes either stock balance.
/// </summary>
public static class LotReceiptPlanner
{
    private sealed record Identity(string Code, DateOnly? Manufacture, DateOnly? Expiry, int? LotId);

    public static LotReceiptPlan Plan(int warehouseId, int importCheckId,
        IReadOnlyList<LotReceiptSource> sources, IReadOnlyList<LotReceiptInput> inputs,
        IReadOnlyList<LotReceiptLocation> locations, IReadOnlyList<LotReceiptIdentity> existingLots)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(existingLots);
        if (warehouseId <= 0 || importCheckId <= 0)
            throw Invalid("CONTEXT", null, "Cần kho nhận và biên bản kiểm hàng hiện hành.");
        if (sources.Count is < 1 or > 50 || inputs.Count is < 1 or > 500)
            throw Invalid("LINE_COUNT", null, "Phân bổ từ 1 đến 50 dòng nhập và tối đa 500 dòng lô.");

        var sourceById = new Dictionary<int, LotReceiptSource>();
        var locationById = new Dictionary<int, LotReceiptLocation>();
        foreach (var location in locations)
            if (location is null || location.LocationId <= 0 || !locationById.TryAdd(location.LocationId, location))
                throw Invalid("LOCATION", null, "Danh sách vị trí không hợp lệ hoặc bị trùng.");
        foreach (var source in sources)
        {
            if (source is null || source.ImportDetailId <= 0 || source.ProductId <= 0
                || source.WarehouseId != warehouseId || !sourceById.TryAdd(source.ImportDetailId, source))
                throw Invalid("SOURCE", source?.ImportDetailId, "Dòng nhập phải thuộc đúng kho và không bị trùng.");
            if (!Amount(source.BaseQuantity, positive: true) || !Amount(source.GoodBaseQuantity)
                || !Amount(source.BadBaseQuantity) || source.GoodBaseQuantity + source.BadBaseQuantity != source.BaseQuantity
                || !Amount(source.ApprovedUnitPrice)
                || source.ReceivingFactor <= 0 || source.ReceivingFactor > 99999999.9999m
                || decimal.Round(source.ReceivingFactor, 4) != source.ReceivingFactor)
                throw Invalid("SOURCE_AMOUNT", source.ImportDetailId, "Ảnh chụp số lượng, kiểm hàng, giá hoặc hệ số không hợp lệ.");
            if (!ValidLocation(source.GoodLocationId, quarantine: false)
                || (source.BadBaseQuantity > 0 && (source.QuarantineLocationId is not int quarantine || !ValidLocation(quarantine, true))))
                throw Invalid("LOCATION", source.ImportDetailId, "Ô đạt và ô cách ly phải đang hoạt động trong kho nhận.");
        }

        bool ValidLocation(int id, bool quarantine) => locationById.TryGetValue(id, out var location)
            && location.WarehouseId == warehouseId && location.IsActive && location.IsQuarantine == quarantine;

        var identities = new Dictionary<(int Product, string Code), Identity>();
        var lotIds = new HashSet<int>();
        foreach (var lot in existingLots)
        {
            if (lot is null || lot.LotId <= 0 || lot.ProductId <= 0 || !lotIds.Add(lot.LotId))
                throw Invalid("LOT_CATALOG", null, "Danh mục lô hiện tại không hợp lệ hoặc bị trùng khóa.");
            if (!lot.IsVerified) continue;
            string code = Code(lot.LotCode, null);
            if (lot.ManufactureDate > lot.ExpiryDate
                || !identities.TryAdd(Key(lot.ProductId, code), new(code, lot.ManufactureDate, lot.ExpiryDate, lot.LotId)))
                throw Invalid("LOT_CATALOG", null, "Danh mục lô có ngày hoặc mã lô mâu thuẫn.");
        }

        var allocations = new Dictionary<int, List<LotReceiptAllocation>>();
        var seen = new HashSet<(int Line, string Code)>();
        foreach (var input in inputs)
        {
            if (input is null || !sourceById.TryGetValue(input.ImportDetailId, out var source))
                throw Invalid("FOREIGN_LINE", input?.ImportDetailId, "Lô không thuộc dòng nhập đang phân bổ.");
            string code = Code(input.LotCode, input.ImportDetailId);
            var key = Key(source.ProductId, code);
            if (!seen.Add((input.ImportDetailId, key.Code)))
                throw Invalid("DUPLICATE_LOT", input.ImportDetailId, "Gộp số đạt và lỗi của cùng một lô trên một dòng nhập.");
            if (input.ManufactureDate > input.ExpiryDate || (source.ExpiryRequired && input.ExpiryDate is null))
                throw Invalid("DATES", input.ImportDetailId, "Ngày sản xuất không sau hạn dùng; SKU bắt buộc hạn phải có hạn dùng.");
            if (!Amount(input.GoodQuantity) || !Amount(input.BadQuantity)
                || input.GoodQuantity + input.BadQuantity == 0
                || !Enum.IsDefined(input.QuantityBasis))
                throw Invalid("QUANTITY", input.ImportDetailId, "Số lượng lô phải hợp lệ và lớn hơn không ở ít nhất một phần đạt/lỗi.");
            decimal good = Convert(input.GoodQuantity, input.QuantityBasis, source);
            decimal bad = Convert(input.BadQuantity, input.QuantityBasis, source);
            if (identities.TryGetValue(key, out var identity))
            {
                // The future posting adapter must also compare using SQL collation under lock.
                if (identity.Code != code || identity.Manufacture != input.ManufactureDate || identity.Expiry != input.ExpiryDate)
                    throw Invalid("LOT_METADATA", input.ImportDetailId, "Cùng SKU và mã lô phải giữ nguyên mã, ngày sản xuất và hạn dùng.");
            }
            else
            {
                identity = new(code, input.ManufactureDate, input.ExpiryDate, null);
                identities.Add(key, identity);
            }
            if (!allocations.TryGetValue(input.ImportDetailId, out var rows))
                allocations.Add(input.ImportDetailId, rows = []);
            rows.Add(new(source.ImportDetailId, source.ProductId, identity.LotId, code,
                input.ManufactureDate, input.ExpiryDate, source.GoodLocationId,
                bad > 0 ? source.QuarantineLocationId : null, good, bad));
        }

        var plans = new List<LotReceiptLinePlan>();
        foreach (var source in sources.OrderBy(row => row.ImportDetailId))
        {
            if (!allocations.TryGetValue(source.ImportDetailId, out var rows))
                throw Invalid("MISSING_LINE", source.ImportDetailId, "Mỗi dòng nhập theo lô cần được phân bổ đủ.");
            decimal good = Sum(rows.Select(row => row.GoodBaseQuantity), source.ImportDetailId);
            decimal bad = Sum(rows.Select(row => row.BadBaseQuantity), source.ImportDetailId);
            if (good != source.GoodBaseQuantity || bad != source.BadBaseQuantity)
                throw Invalid("QUALITY_TOTAL", source.ImportDetailId, "Tổng lô đạt/lỗi phải khớp từng phần của biên bản kiểm hàng hiện hành.");
            plans.Add(new(source.ImportDetailId, source.ProductId, source.BaseQuantity, source.ReceivingFactor,
                source.ApprovedUnitPrice, Array.AsReadOnly(rows.OrderBy(row => row.LotCode, StringComparer.Ordinal).ToArray())));
        }
        return new(warehouseId, importCheckId, plans.AsReadOnly());
    }

    private static decimal Convert(decimal amount, LotReceiptQuantityBasis basis, LotReceiptSource source)
    {
        decimal quantity;
        try { quantity = basis == LotReceiptQuantityBasis.ReceivingUnit ? checked(amount * source.ReceivingFactor) : amount; }
        catch (OverflowException) { throw Invalid("CONVERSION", source.ImportDetailId, OrderUnits.InvalidAmount); }
        if (!Amount(quantity)) throw Invalid("CONVERSION", source.ImportDetailId, OrderUnits.InvalidAmount);
        return quantity;
    }

    private static decimal Sum(IEnumerable<decimal> quantities, int lineId)
    {
        decimal total = 0;
        foreach (decimal quantity in quantities)
        {
            total += quantity; // At most 500 valid decimal(18,2) values, within System.Decimal.
            if (!Amount(total)) throw Invalid("QUANTITY", lineId, "Tổng số lượng lô vượt giới hạn lưu trữ.");
        }
        return total;
    }

    private static bool Amount(decimal value, bool positive = false) => DocumentRules.IsAmount(value) && (!positive || value > 0);
    private static (int Product, string Code) Key(int product, string code) => (product, code.ToUpperInvariant());
    private static string Code(string? input, int? lineId)
    {
        string code = input?.Trim() ?? "";
        if (code.Length is < 1 or > 80 || code.Any(char.IsControl)
            || string.Equals(code, "__UNVERIFIED__", StringComparison.OrdinalIgnoreCase))
            throw Invalid("LOT_CODE", lineId, "Mã lô cần từ 1 đến 80 ký tự, không dùng mã dành cho tồn chưa xác minh.");
        return code;
    }

    private static LotReceiptValidationException Invalid(string code, int? lineId, string message) => new(code, lineId, message);
}
