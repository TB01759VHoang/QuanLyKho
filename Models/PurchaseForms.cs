using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace QuanLyKho.Models;

public sealed class PurchaseOrderForm
{
    [StringLength(350)]public string? OverlapReason {get;set;}
    [BindNever] public string[] Overlaps {get;set;}=[];
    [BindNever] public int EditId { get; set; }
    public string? Version { get; set; }
    [Display(Name = "Mã đơn"), Required, StringLength(30)]
    public string Code { get; set; } = "";

    [Display(Name = "Nhà cung cấp"), Range(1, int.MaxValue)]
    public int SupplierId { get; set; }

    [Display(Name = "Kho nhận"), Range(1, int.MaxValue)]
    public int WarehouseId { get; set; }

    public List<OrderLineInput> Lines { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Suppliers { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Warehouses { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Products { get; set; } = [];
    [BindNever] public IReadOnlyList<TransactionUnitChoice> UnitChoices { get; set; } = [];
}

public sealed class OrderLineInput
{
    public int TransactionUnitId { get; set; }
    public int SourceLineId { get; set; }
    [BindNever] public OrderUnitSnapshot? Unit { get; set; }
    [Range(1, int.MaxValue, ErrorMessage = "Chọn sản phẩm hợp lệ.")] public int ProductId { get; set; }
    [Quantity(true), Display(Name = "Số lượng")] public decimal Quantity { get; set; }
    [Quantity(true), Display(Name = "Đơn giá")] public decimal UnitPrice { get; set; }
}

public sealed class CreateImportForm
{
    [StringLength(80)] public string? Waybill {get;set;}
    [StringLength(300)] public string? SplitReason {get;set;}
    [BindNever] public int EditId { get; set; }
    public string? Version { get; set; }
    [Display(Name = "Mã phiếu nhập"), Required, StringLength(30)]
    public string Code { get; set; } = "";

    public List<ImportLineInput> Lines { get; set; } = [];
    [BindNever] public int OrderId { get; set; }
    [BindNever] public string OrderCode { get; set; } = "";
    [BindNever] public IReadOnlyList<PurchaseLineSummary> OrderLines { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Locations { get; set; } = [];
}

public sealed class ImportLineInput
{
    public int OrderDetailId { get; set; }
    public int LocationId { get; set; }
    [Quantity, Display(Name = "Số lượng")] public decimal Quantity { get; set; }
}

public sealed record ReceiptPriority(int ImportId,int WarehouseId,int Affected,DateOnly? NeededOn,int Urgent,bool Blocked);
public sealed class ImportInspectionForm
{
    public List<InspectionLineInput> Lines { get; set; } = [];
    [StringLength(300)] public string? Note { get; set; }
}

public sealed class InspectionLineInput
{
    public int ImportDetailId { get; set; }
    [Quantity, Display(Name = "Số đạt")] public decimal GoodQuantity { get; set; }
    [Quantity, Display(Name = "Số lỗi")] public decimal BadQuantity { get; set; }
    public int? QuarantineLocationId { get; set; }
}

public sealed record PurchaseSummary(int Id, string Code, string Supplier, string Warehouse, DateOnly Date, string Status, string Stage);
public sealed record PurchaseLineSummary(int Id, string Product, decimal Quantity, decimal UnitPrice, decimal Received,
    string? UnitLabel = null, decimal? UnitFactor = null, decimal Rejected = 0, decimal RejectedReturned = 0)
{
    public decimal Closed {get;init;}
    public decimal Waiting {get;init;}
    public decimal Remaining => Math.Max(0,Quantity - Received - Closed);
    public decimal? ReceivingFactor => UnitFactor is decimal factor &&
        decimal.Round(Remaining / factor,2) * factor == Remaining ? factor : null;
    public string? ReceivingUnit => ReceivingFactor is not null ? UnitLabel : UnitFactor is not null ? "đơn vị cơ sở" : null;
}
public sealed record ImportSummary(int Id, string Code, DateTime Date, string Status);
public sealed record PurchaseDetails(PurchaseOrder Order, string Supplier, string Warehouse,
    IReadOnlyList<PurchaseLineSummary> Lines, IReadOnlyList<ImportSummary> Receipts,
    string Version, PurchaseApproval? Approval);
public sealed record PurchaseApproval(string Actor, DateTime CreatedAt);
public sealed record ReceiptLineSummary(int Id, string Product, string Location, decimal Quantity, string BaseUnit);
public sealed record ReceiptQualityLine(int Id, decimal Good, decimal Bad, string? Quarantine, decimal Returned);
public sealed record ReceiptDetails(ImportReceipt Receipt, string Warehouse, IReadOnlyList<ReceiptLineSummary> Lines,
    IReadOnlyList<ImportCheck> Checks, long? PostingId, Guid RequestId,
    IReadOnlyList<ReceiptQualityLine> Quality, IReadOnlyList<SelectListItem> QuarantineLocations);




