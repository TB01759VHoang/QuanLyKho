using System.Globalization;
using System.Text;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

/// <summary>Pure planning and reporting rules for operational lot workflows.</summary>
public static class LotOperationsPlanner
{
    private static readonly HashSet<string> InternalMovementTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "TRANSFER_OUT", "TRANSFER_IN", "TRANSFER_SHIP", "TRANSFER_RECEIVE"
    };

    public static LotLabel CreateLabel(LotLabelInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireToken(input.ProductCode, nameof(input.ProductCode), 80);
        RequireToken(input.LotCode, nameof(input.LotCode), 80);
        RequireToken(input.WarehouseCode, nameof(input.WarehouseCode), 40);
        RequireToken(input.LocationCode, nameof(input.LocationCode), 40);
        if (string.IsNullOrWhiteSpace(input.ProductName) || input.ProductName.Length > 200)
            throw Invalid("Tên sản phẩm không hợp lệ.");
        if (!DocumentRules.IsAmount(input.Quantity) || input.Quantity <= 0)
            throw Invalid("Số lượng nhãn phải dương và có tối đa hai chữ số thập phân.");
        if (input.ManufactureDate is DateOnly made && input.ExpiryDate is DateOnly expiry && made > expiry)
            throw Invalid("Ngày sản xuất không được sau hạn dùng.");

        string payload = string.Join('|',
            "LOT", input.ProductCode.Trim(), input.LotCode.Trim(),
            input.WarehouseCode.Trim(), input.LocationCode.Trim(),
            input.Quantity.ToString("0.##", CultureInfo.InvariantCulture),
            input.ManufactureDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            input.ExpiryDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "");
        string checksum = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(payload)))[..12];
        string barcode = payload + "|" + checksum;
        return new(input.ProductCode.Trim(), input.ProductName.Trim(), input.LotCode.Trim(), input.ManufactureDate,
            input.ExpiryDate, input.Quantity, input.WarehouseCode.Trim(), input.LocationCode.Trim(), barcode,
            $"{input.ProductCode.Trim()} · Lô {input.LotCode.Trim()}");
    }

    public static IReadOnlyList<LotExpiryRow> FindExpiring(
        IEnumerable<LotExpirySnapshot> snapshots, DateOnly warehouseDate, int withinDays)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        if (withinDays is < 0 or > 3660) throw Invalid("Khoảng ngày hết hạn không hợp lệ.");
        return snapshots.Where(row => row.Quantity > 0 && row.ExpiryDate is DateOnly expiry
                && expiry >= warehouseDate && expiry <= warehouseDate.AddDays(withinDays))
            .Select(row => new LotExpiryRow(row.WarehouseId, row.WarehouseCode, row.LocationCode, row.ProductCode,
                row.ProductName, row.LotId, row.LotCode, row.Quantity, row.ExpiryDate!.Value,
                row.ExpiryDate.Value.DayNumber - warehouseDate.DayNumber, row.IsQuarantine))
            .OrderBy(row => row.ExpiryDate).ThenBy(row => row.ProductCode, StringComparer.Ordinal)
            .ThenBy(row => row.LotCode, StringComparer.Ordinal).ThenBy(row => row.LocationCode, StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<LotTurnoverRow> CalculateTurnover(
        IEnumerable<LotTurnoverEvent> events, IReadOnlyDictionary<int, decimal> openingStock,
        IReadOnlyDictionary<int, decimal> closingStock, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(openingStock);
        ArgumentNullException.ThrowIfNull(closingStock);
        if (to < from) throw Invalid("Khoảng ngày vòng quay không hợp lệ.");
        int days = to.DayNumber - from.DayNumber + 1;
        var grouped = events.Where(row => row.ChangedAt.Date >= from.ToDateTime(TimeOnly.MinValue).Date
                && row.ChangedAt.Date <= to.ToDateTime(TimeOnly.MaxValue).Date
                && !InternalMovementTypes.Contains(row.ChangeType))
            .GroupBy(row => new { row.ProductId, row.ProductCode, row.ProductName })
            .Select(group =>
            {
                decimal outbound = group.Where(row => IsSaleOutbound(row.ChangeType))
                    .Sum(row => Math.Max(0m, -row.QuantityChange));
                decimal opening = openingStock.TryGetValue(group.Key.ProductId, out var start) ? start : 0m;
                decimal closing = closingStock.TryGetValue(group.Key.ProductId, out var end) ? end : 0m;
                decimal average = (opening + closing) / 2m;
                return new LotTurnoverRow(group.Key.ProductId, group.Key.ProductCode, group.Key.ProductName,
                    outbound, average, average == 0m ? 0m : decimal.Round(outbound / average, 4), days);
            })
            .OrderByDescending(row => row.Turnover).ThenBy(row => row.ProductCode, StringComparer.Ordinal)
            .ToArray();
        return grouped;
    }

    public static IReadOnlyList<LotTurnoverRow> CalculateTurnover(
        IEnumerable<LotTurnoverSnapshot> snapshots, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        if (to < from) throw Invalid("Khoảng ngày vòng quay không hợp lệ.");
        return snapshots.Select(row =>
        {
            decimal opening = row.CurrentQuantity - row.ChangeSinceStart;
            decimal closing = row.CurrentQuantity - row.ChangeAfterEnd;
            if (opening < 0m || closing < 0m || row.OutboundQuantity < 0m)
                throw Invalid("Lịch sử tồn không khớp số dư; cần đối soát trước khi tính vòng quay.");
            decimal average = (opening + closing) / 2m;
            return new LotTurnoverRow(row.ProductId, row.ProductCode, row.ProductName, row.OutboundQuantity,
                average, average == 0m ? 0m : decimal.Round(row.OutboundQuantity / average, 4), to.DayNumber - from.DayNumber + 1);
        }).OrderByDescending(row => row.Turnover).ThenBy(row => row.ProductCode, StringComparer.Ordinal).ToArray();
    }

    public static IReadOnlyList<LotCardRow> BuildLotCard(IEnumerable<LotCardEvent> events, decimal openingQuantity)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (!DocumentRules.IsAmount(openingQuantity) || openingQuantity < 0m) throw Invalid("Tồn đầu kỳ không hợp lệ.");
        decimal running = openingQuantity;
        var rows = new List<LotCardRow>();
        foreach (var row in events.OrderBy(row => row.ChangedAt).ThenBy(row => row.PostingId))
        {
            if (!DocumentRules.IsAmount(Math.Abs(row.QuantityChange))) throw Invalid("Biến động thẻ kho không hợp lệ.");
            running += row.QuantityChange;
            if (running < 0m) throw Invalid("Thẻ kho tạo số dư âm.");
            rows.Add(new(row.PostingId, row.ChangeType, row.ChangedAt, row.QuantityChange, running, row.Employee));
        }
        return rows;
    }

    private static bool IsSaleOutbound(string changeType)
        => changeType.Equals("EXPORT", StringComparison.OrdinalIgnoreCase)
            || changeType.Equals("SALES_EXPORT", StringComparison.OrdinalIgnoreCase);

    private static void RequireToken(string? value, string name, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim() != value || value.Length > max || value.Contains('|'))
            throw Invalid($"{name} không hợp lệ.");
    }

    private static LotOperationsValidationException Invalid(string message) => new(message);
}

public sealed class LotOperationsValidationException(string message) : Exception(message);
