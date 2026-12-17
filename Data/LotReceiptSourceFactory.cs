using QuanLyKho.Models;

namespace QuanLyKho.Data;

/// <summary>
/// Builds planner inputs from server-loaded document snapshots, never a posted form.
/// It does not authorize access or establish transaction consistency; the calling adapter must do both.
/// </summary>
public static class LotReceiptSourceFactory
{
    public static LotReceiptSources Create(ImportReceipt receipt, PurchaseOrder order,
        IReadOnlyList<ImportDetail> details, IReadOnlyList<PurchaseOrderDetail> orderLines,
        IReadOnlyList<ImportCheck> checks, IReadOnlyList<ImportCheckDetail> latestInspectionLines,
        IReadOnlyList<LotReceiptPolicy> policies)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(orderLines);
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(latestInspectionLines);
        ArgumentNullException.ThrowIfNull(policies);
        if (receipt.ImportId <= 0 || receipt.WarehouseId <= 0 || receipt.Status != "CHECKING"
            || order.PurchaseOrderId <= 0 || receipt.PurchaseOrderId != order.PurchaseOrderId
            || order.WarehouseId != receipt.WarehouseId || order.SupplierId != receipt.SupplierId
            || order.Status is not ("APPROVED" or "PARTIAL"))
            throw Invalid("DOCUMENT", null, "Phiếu nhập phải thuộc đúng đơn mua đã duyệt và còn ở bước kiểm hàng.");
        if (details.Count is < 1 or > 50 || policies.Count == 0)
            throw Invalid("LINE_COUNT", null, "Cần dòng nhập và cấu hình SKU trong phạm vi phân bổ lô.");

        var purchaseById = new Dictionary<int, PurchaseOrderDetail>();
        foreach (var line in orderLines)
            if (line is null || line.OrderDetailId <= 0 || line.PurchaseOrderId != order.PurchaseOrderId
                || !purchaseById.TryAdd(line.OrderDetailId, line))
                throw Invalid("ORDER_SNAPSHOT", null, "Ảnh chụp dòng đơn mua không hợp lệ hoặc bị trùng.");
        var detailIds = new HashSet<int>();
        foreach (var detail in details)
            if (detail is null || detail.ImportDetailId <= 0 || !detailIds.Add(detail.ImportDetailId)
                || detail.ImportId != receipt.ImportId || detail.WarehouseId != receipt.WarehouseId
                || detail.PurchaseOrderId != order.PurchaseOrderId
                || detail.OrderDetailId is not int orderLineId || !purchaseById.TryGetValue(orderLineId, out var ordered)
                || detail.ProductId <= 0 || detail.ProductId != ordered.ProductId || detail.UnitCost != ordered.UnitPrice)
                throw Invalid("ORDER_SNAPSHOT", detail?.ImportDetailId, "Dòng nhập phải giữ đúng SKU, dòng đơn và giá đã duyệt.");
        var checkIds = new HashSet<int>();
        foreach (var check in checks)
            if (check is null || check.ImportCheckId <= 0 || check.ImportId != receipt.ImportId || !checkIds.Add(check.ImportCheckId))
                throw Invalid("INSPECTION_SNAPSHOT", null, "Danh sách biên bản kiểm hàng không thuộc đúng phiếu nhập.");
        if (checkIds.Count == 0)
            throw Invalid("INSPECTION_SNAPSHOT", null, "Cần biên bản kiểm hàng trước khi phân bổ lô.");
        int latestId = checkIds.Max(); // Same ordering as ImportsController and the current posting procedure.
        var qualityById = new Dictionary<int, ImportCheckDetail>();
        foreach (var line in latestInspectionLines)
            if (line is null || line.ImportCheckId != latestId || line.ImportId != receipt.ImportId
                || !detailIds.Contains(line.ImportDetailId) || !qualityById.TryAdd(line.ImportDetailId, line))
                throw Invalid("INSPECTION_SNAPSHOT", line?.ImportDetailId, "Phải dùng đủ dòng của biên bản kiểm hàng mới nhất.");
        if (qualityById.Count != details.Count)
            throw Invalid("INSPECTION_SNAPSHOT", null, "Biên bản kiểm hàng chưa phủ đủ dòng nhập.");
        var policyByProduct = new Dictionary<int, LotReceiptPolicy>();
        foreach (var policy in policies)
            if (policy is null || policy.ProductId <= 0 || !policyByProduct.TryAdd(policy.ProductId, policy))
                throw Invalid("POLICY_SNAPSHOT", null, "Mỗi SKU chỉ có một cấu hình lô hiện hành.");

        var result = new List<LotReceiptSource>();
        foreach (var detail in details.OrderBy(row => row.ImportDetailId))
        {
            if (!policyByProduct.TryGetValue(detail.ProductId, out var policy)) continue;
            var ordered = purchaseById[detail.OrderDetailId!.Value];
            var quality = qualityById[detail.ImportDetailId];
            result.Add(new(detail.ImportDetailId, receipt.WarehouseId, detail.ProductId, detail.LocationId,
                detail.Quantity, quality.GoodQuantity, quality.BadQuantity, quality.QuarantineLocationId,
                ordered.UnitFactor ?? 1m, ordered.UnitPrice, policy.ExpiryRequired));
        }
        if (result.Count == 0)
            throw Invalid("POLICY_SNAPSHOT", null, "Phiếu nhập không có SKU thuộc phạm vi lô đã chọn.");
        return new(latestId, result.AsReadOnly());
    }

    private static LotReceiptValidationException Invalid(string code, int? lineId, string message) => new(code, lineId, message);
}
