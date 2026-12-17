namespace QuanLyKho.Data;

public static class PermissionLabels
{
    public static IReadOnlyDictionary<string, string> All { get; } = new Dictionary<string, string>
    {
        [Access.Audit]="Đọc sổ đối soát theo kho",
        [Access.RefundCreate]="Lập khoản chờ hoàn",
        [Access.RefundConfirm]="Xác nhận thu, chi và điều chỉnh tiền hoàn",
        [Access.RefundHigh]="Xác nhận hoàn tiền từ hạn mức (cần quyền xác nhận)",
        [Access.SupplySuggest]="Đề xuất bổ sung hàng",
        [Access.Drive]="Giao chuyến được phân công",
        [Access.DepartmentRead] = "Xem yêu cầu xuất nội bộ",
        [Access.DepartmentCreate] = "Lập yêu cầu xuất nội bộ",
        [Access.DepartmentApprove] = "Trưởng phòng duyệt",
        [Access.DepartmentWarehouseApprove] = "Quản lý kho duyệt yêu cầu",
        [Access.DepartmentIssue] = "Cấp hàng nội bộ đã duyệt",
        [Access.ViewPrices] = "Xem và nhập giá mua",
        [Access.EditListPrice] = "Thiết lập giá niêm yết",
        [Access.CreateSalesCustomer] = "Tạo khách hàng từ đơn bán",
        [Access.SalesPrices] = "Xem và nhập giá bán",
        [Access.SalesStock] = "Tra tồn có thể bán",
        [Access.CatalogRead] = "Xem danh mục",
        [Access.WarehouseRead] = "Xem kho, tồn và lịch sử",
        [Access.ManageCatalog] = "Quản lý danh mục",
        [Access.PurchaseRead] = "Xem mua và nhập",
        [Access.PurchaseWrite] = "Lập đơn mua",
        [Access.ApprovePurchase] = "Duyệt đơn mua",
        [Access.Receive] = "Lập phiếu nhập",
        [Access.Inspect] = "Kiểm hàng nhập",
        [Access.PostImport] = "Chốt nhập",
        [Access.SalesRead] = "Xem bán và xuất",
        [Access.SalesWrite] = "Lập đơn bán",
        [Access.ApproveSales] = "Duyệt đơn bán",
        [Access.Export] = "Lập phiếu xuất",
        [Access.PostExport] = "Chốt xuất",
        [Access.Deliver] = "Giao hàng",
        [Access.Transfer] = "Lập chuyển kho",
        [Access.PostTransfer] = "Chốt chuyển kho",
        [Access.ReturnWrite] = "Lập phiếu trả",
        [Access.PostReturn] = "Chốt trả",
        [Access.Count] = "Lập và ghi kiểm kê",
        [Access.ApproveCount] = "Duyệt kiểm kê",
        [Access.PostCount] = "Chốt kiểm kê"
    };
}
