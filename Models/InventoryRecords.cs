using Microsoft.AspNetCore.Mvc.Rendering;

namespace QuanLyKho.Models;

public sealed class StockHistory
{
    public long PostingId { get; set; }
    public string ChangeType { get; set; } = "";
    public int DetailId { get; set; }
    public int WarehouseId { get; set; }
    public int LocationId { get; set; }
    public int ProductId { get; set; }
    public decimal QuantityChange { get; set; }
    public int ChangedBy { get; set; }
    public DateTime ChangedAt { get; set; }
}

public sealed record StockRow(int WarehouseId,int ProductId,string Warehouse, string Location, string Code, string Product, string Unit, decimal Quantity, bool Quarantine);
public sealed record StockList(int? WarehouseId, string? Search, int Page, int PageCount, IReadOnlyList<StockRow> Items, IReadOnlyList<SelectListItem> Warehouses,
    int? ProductId = null, StockFocus? Focus = null);
public sealed record StockFocus(string Warehouse, string Product, string Unit, decimal Eligible, decimal Held, decimal Available);
public sealed record HistoryRow(long PostingId, string Type, int WarehouseId, string Warehouse, string Location,
    string Product, decimal Change, string Employee, DateTime ChangedAt, int? ImportId, int? ExportId, int? TransferId, int? SalesReturnId, int? PurchaseReturnId, int? StockCheckId);
public sealed record HistoryList(int? WarehouseId, string? Search, DateOnly? From, DateOnly? To,
    int Page, int PageCount, IReadOnlyList<HistoryRow> Items, IReadOnlyList<SelectListItem> Warehouses, string? Movement=null)
{
    public static string Label(string kind)=>kind switch
    {
        "IMPORT"=>"Nhập mua", "IMPORT_QUARANTINE"=>"Nhập cách ly", "EXPORT"=>"Xuất bán",
        "DEPARTMENT_ISSUE"=>"Xuất nội bộ","ADJUST"=>"Điều chỉnh","SALES_RETURN"=>"Khách trả",
        "PURCHASE_RETURN"=>"Trả nhà cung cấp","TRANSFER_IN"=>"Chuyển đến","TRANSFER_OUT"=>"Chuyển đi",_=>kind
    };
}


