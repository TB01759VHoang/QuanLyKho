namespace QuanLyKho.Models;

public sealed class StockTransfer
{
    public int TransferId { get; set; }
    public string TransferCode { get; set; } = "";
    public int FromWarehouseId { get; set; }
    public int ToWarehouseId { get; set; }
    public DateTime TransferDate { get; set; }
    public string Status { get; set; } = "APPROVED";
    public int CreatedBy { get; set; }
}

public sealed class StockTransferDetail
{
    public int TransferDetailId { get; set; }
    public int TransferId { get; set; }
    public int FromWarehouseId { get; set; }
    public int ToWarehouseId { get; set; }
    public int ProductId { get; set; }
    public int FromLocationId { get; set; }
    public int ToLocationId { get; set; }
    public decimal Quantity { get; set; }
}

public sealed class SalesReturn
{
    public int SalesReturnId { get; set; }
    public string ReturnCode { get; set; } = "";
    public int CustomerId { get; set; }
    public int ExportId { get; set; }
    public DateTime ReturnDate { get; set; }
    public int WarehouseId { get; set; }
    public int CreatedBy { get; set; }
    public string Status { get; set; } = "APPROVED";
    public string? Reason { get; set; }
}

public sealed class ReturnDetail
{
    public int ReturnDetailId { get; set; }
    public int SalesReturnId { get; set; }
    public int ProductId { get; set; }
    public int WarehouseId { get; set; }
    public int LocationId { get; set; }
    public int ExportId { get; set; }
    public int ExportDetailId { get; set; }
    public decimal Quantity { get; set; }
    public string Condition { get; set; } = "GOOD";
}

public sealed class PurchaseReturn
{
    public int PurchaseReturnId { get; set; }
    public string ReturnCode { get; set; } = "";
    public int SupplierId { get; set; }
    public int ImportId { get; set; }
    public DateTime ReturnDate { get; set; }
    public int WarehouseId { get; set; }
    public int CreatedBy { get; set; }
    public string Status { get; set; } = "APPROVED";
    public string? Reason { get; set; }
}

public sealed class PurchaseReturnDetail
{
    public int PurchaseReturnDetailId { get; set; }
    public int PurchaseReturnId { get; set; }
    public int ProductId { get; set; }
    public int WarehouseId { get; set; }
    public int LocationId { get; set; }
    public int ImportId { get; set; }
    public int ImportDetailId { get; set; }
    public decimal Quantity { get; set; }
}

public sealed class StockCheck
{
    public int StockCheckId { get; set; }
    public string CheckCode { get; set; } = "";
    public int WarehouseId { get; set; }
    public DateOnly CheckDate { get; set; }
    public string Status { get; set; } = "COUNTING";
    public int CreatedBy { get; set; }
    public bool EnforceRecount { get; set; }
    public int? ApprovedByEmployeeId { get; set; }
    public DateTime? ReviewedAt { get; set; }
}

public sealed class StockCheckDetail
{
    public int StockCheckDetailId { get; set; }
    public int StockCheckId { get; set; }
    public int ProductId { get; set; }
    public int LocationId { get; set; }
    public int WarehouseId { get; set; }
    public decimal SystemQuantity { get; set; }
    public decimal? ActualQuantity { get; set; }
    public int? CountedByEmployeeId { get; set; }
    public DateTime? CountedAt { get; set; }
    public DateTime? SnapshotStockVersion { get; set; }
}

public sealed class StockCheckRecount
{
    public int StockCheckDetailId { get; set; }
    public decimal FirstQuantity { get; set; }
    public decimal Quantity { get; set; }
    public int EmployeeId { get; set; }
    public DateTime RecordedAt { get; set; }
}

public sealed class StockAdjustment
{
    public int AdjustmentId { get; set; }
    public string AdjustmentCode { get; set; } = "";
    public int? StockCheckId { get; set; }
    public int WarehouseId { get; set; }
    public string Reason { get; set; } = "";
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Status { get; set; } = "APPROVED";
}

public sealed class StockAdjustmentDetail
{
    public int AdjustmentDetailId { get; set; }
    public int AdjustmentId { get; set; }
    public int? StockCheckId { get; set; }
    public int? StockCheckDetailId { get; set; }
    public int ProductId { get; set; }
    public int LocationId { get; set; }
    public int WarehouseId { get; set; }
    public decimal QuantityChange { get; set; }
}

