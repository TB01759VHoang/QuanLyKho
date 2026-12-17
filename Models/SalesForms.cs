using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace QuanLyKho.Models;

public sealed class SalesOrderForm
{
    [BindNever] public int EditId { get; set; }
    public string? Version { get; set; }
    [Display(Name = "Mã đơn bán"), Required, StringLength(30)] public string Code { get; set; } = "";
    [Display(Name = "Khách hàng"), Range(1, int.MaxValue)] public int CustomerId { get; set; }
    [Display(Name = "Kho xuất"), Range(1, int.MaxValue)] public int WarehouseId { get; set; }
    public List<OrderLineInput> Lines { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Customers { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Warehouses { get; set; } = [];
    [BindNever] public IReadOnlyList<SalesProductChoice> Products { get; set; } = [];
    [BindNever] public IReadOnlyList<TransactionUnitChoice> UnitChoices { get; set; } = [];
}

public sealed record SalesProductChoice(int Id, string Code, string Name, string Unit, decimal? ListPrice);

public sealed record SalesSummary(int Id, string Code, string Customer, string Warehouse, DateTime Date, string Status);
public sealed record SalesLineSummary(int Id, int ProductId, string Product, decimal Quantity, decimal UnitPrice, decimal Exported, decimal Delivered, decimal Held, decimal Cancelled,
    int? TransactionUnitId = null, string? UnitLabel = null, decimal? UnitFactor = null)
{
    public decimal Remaining => Quantity - Exported - Cancelled;
}
public sealed record SalesDetails(SalesOrder Order, string Customer, string Warehouse, IReadOnlyList<SalesLineSummary> Lines, IReadOnlyList<ExportSummary> Receipts,
    string Version, string? Creator, string? Approver, IReadOnlyList<SalesDeliverySummary> Deliveries, string? ReleaseReason, byte ReservationMode);
public sealed record SalesDeliverySummary(string Code, string Status, string ExportCode);

public sealed class SalesLineProgress
{
    public int SalesOrderDetailId { get; set; }
    public int SalesOrderId { get; set; }
    public decimal Quantity { get; set; }
    public decimal Exported { get; set; }
    public decimal Delivered { get; set; }
    public decimal Held { get; set; }
    public decimal Cancelled { get; set; }
}
public sealed record ExportSummary(int Id, string Code, DateTime Date, string Status);

public sealed class CreateExportForm
{
    [BindNever] public int EditId { get; set; }
    public string? Version { get; set; }
    [Display(Name = "Mã phiếu xuất"), Required, StringLength(30)] public string Code { get; set; } = "";
    public List<ExportLineInput> Lines { get; set; } = [];
    [BindNever] public int OrderId { get; set; }
    [BindNever] public string OrderCode { get; set; } = "";
    [BindNever] public IReadOnlyList<SalesLineSummary> OrderLines { get; set; } = [];
    [BindNever] public IReadOnlyList<StockChoice> Stock { get; set; } = [];
}

public sealed class ExportLineInput
{
    public int SalesOrderDetailId { get; set; }
    public int LocationId { get; set; }
    [Quantity, Display(Name = "Số lượng")] public decimal Quantity { get; set; }
}

public sealed record StockChoice(int ProductId, int LocationId, string Code, decimal Quantity);
public sealed record ExportLineSummary(int Id, string Product, string Location, decimal Quantity, decimal Allocated, decimal Delivered, string Unit)
{
    public decimal Remaining => Quantity - Allocated;
}
public sealed record DeliverySource(string ExportCode, int? SalesOrderId, string? OrderCode, string Customer,
    string Warehouse, string? WarehouseAddress, string? CustomerAddress, string? ContactName, string? Phone);

public sealed record ExportDetails(ExportReceipt Receipt, string Warehouse, IReadOnlyList<ExportLineSummary> Lines,
    IReadOnlyList<Delivery> Deliveries, long? PostingId, Guid RequestId, IReadOnlyList<DeliveryEvent> Events)
{
    public DeliveryItem[] Items {get;init;}=[];
    public string PostingVersion { get; init; } = "";
}
public sealed record DeliveryItem(int DeliveryId,int DetailId,string Product,string Unit,decimal Quantity);
public sealed class ReceivedLine
{
    public int DetailId {get;set;}
    public decimal? Accepted {get;set;}
}
public sealed record DeliveryEvent(int DeliveryId,string Actor,string ActionName,string Details,DateTime CreatedAt);

public sealed class DeliveryForm
{
    [Required, StringLength(30), Display(Name = "Mã đợt giao")] public string Code { get; set; } = "";
    [StringLength(250), Display(Name = "Địa chỉ giao")] public string? Address { get; set; }
    [StringLength(150), Display(Name = "Người nhận")] public string? Recipient { get; set; }
    [StringLength(24), Display(Name = "Số điện thoại")] public string? Phone { get; set; }
    [StringLength(120), Display(Name = "Đơn vị vận chuyển")] public string? Carrier { get; set; }
    [StringLength(400), Display(Name = "Ghi chú giao nhận")] public string? Note { get; set; }
    [Display(Name = "Hình thức")] public string Method { get; set; } = "INTERNAL";
    [Display(Name = "Ngày giờ dự kiến (giờ Việt Nam)")] public DateTime? Planned { get; set; }
    public string? Revision { get; set; }
    public Guid SubmissionId { get; set; }
    [BindNever, Microsoft.AspNetCore.Mvc.ModelBinding.Validation.ValidateNever] public DeliverySource Source { get; set; } = null!;
    [BindNever] public int? DeliveryId { get; set; }
    [BindNever] public int Sequence { get; set; }
    [BindNever] public bool Confirmed { get; set; }
    public List<DeliveryLineInput> Lines { get; set; } = [];
    [BindNever] public int ExportId { get; set; }
    [BindNever] public IReadOnlyList<ExportLineSummary> SourceLines { get; set; } = [];
}

public sealed class DeliveryLineInput
{
    public int ExportDetailId { get; set; }
    [Quantity, Display(Name = "Số lượng")] public decimal Quantity { get; set; }
}




