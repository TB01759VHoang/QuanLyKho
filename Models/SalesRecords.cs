namespace QuanLyKho.Models;

public sealed class Customer
{
    public int CustomerId { get; set; }
    public string CustomerCode { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public bool IsActive { get; set; }
}

public sealed class ProductBarcode
{
    public int ProductBarcodeId { get; set; }
    public int ProductId { get; set; }
    public string Barcode { get; set; } = "";
}

public sealed class SalesOrder
{
    public int SalesOrderId { get; set; }
    public string OrderCode { get; set; } = "";
    public int CustomerId { get; set; }
    public int WarehouseId { get; set; }
    public DateTime OrderDate { get; set; }
    public int? CreatedByUserId { get; set; }
    public int? ApprovedByUserId { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string Status { get; set; } = "NEW";
}

public sealed class SalesOrderDetail
{
    public int? TransactionUnitId { get; set; }
    public string? UnitLabel { get; set; }
    public decimal? UnitFactor { get; set; }
    public int SalesOrderDetailId { get; set; }
    public int SalesOrderId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

public sealed class ExportReceipt
{
    public int ExportId { get; set; }
    public string ExportCode { get; set; } = "";
    public int? SalesOrderId { get; set; }
    public int WarehouseId { get; set; }
    public int CustomerId { get; set; }
    public DateTime ExportDate { get; set; }
    public int CreatedBy { get; set; }
    public string Status { get; set; } = "APPROVED";
}

public sealed class ExportDetail
{
    public int ExportDetailId { get; set; }
    public int ExportId { get; set; }
    public int ProductId { get; set; }
    public int? SalesOrderId { get; set; }
    public int? SalesOrderDetailId { get; set; }
    public int LocationId { get; set; }
    public int WarehouseId { get; set; }
    public decimal Quantity { get; set; }
}

public sealed class Delivery
{
    public int DeliveryId { get; set; }
    public int ExportId { get; set; }
    public string DeliveryCode { get; set; } = "";
    public string DeliveryAddress { get; set; } = "";
    public DateOnly? DeliveryDate { get; set; }
    public string DeliveryMethod { get; set; } = "LEGACY";
    public string? Recipient { get; set; }
    public string? RecipientPhone { get; set; }
    public DateTime? PlannedUtc { get; set; }
    public string? DeliveryNote { get; set; }
    public string? Carrier { get; set; }
    public string? SavedLines { get; set; }
    public Guid? SubmissionId { get; set; }
    public byte[] Revision { get; set; } = [];
    public string DeliveryStatus { get; set; } = "WAITING";
}

public sealed class DeliveryDetail
{
    public int DeliveryDetailId { get; set; }
    public int DeliveryId { get; set; }
    public int ExportId { get; set; }
    public int ExportDetailId { get; set; }
    public decimal Quantity { get; set; }
}

public sealed class Stock
{
    public int StockId { get; set; }
    public int WarehouseId { get; set; }
    public int LocationId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public DateTime UpdatedAt { get; set; }
}
