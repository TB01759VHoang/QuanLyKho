namespace QuanLyKho.Models;

public sealed class Supplier
{
    public int SupplierId { get; set; }
    public string SupplierCode { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string? TaxCode { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public bool IsActive { get; set; }
    public int? SupplierGroupId { get; set; }
    public string? LegalName { get; set; }
    public int PaymentTermDays { get; set; }
    public decimal? CreditLimit { get; set; }
    public decimal? MinimumOrderValue { get; set; }
    public int DefaultLeadTimeDays { get; set; }
    public string? ReturnPolicy { get; set; }
    public string? WarrantyPolicy { get; set; }
    public string? Notes { get; set; }
    public DateTime ModifiedAt { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

public sealed class WarehouseArea
{
    public int AreaId { get; set; }
    public int WarehouseId { get; set; }
    public string AreaName { get; set; } = "";
}

public sealed class WarehouseShelf
{
    public int ShelfId { get; set; }
    public int AreaId { get; set; }
    public int WarehouseId { get; set; }
    public string ShelfCode { get; set; } = "";
}

public sealed class WarehouseLocation
{
    public int LocationId { get; set; }
    public int ShelfId { get; set; }
    public int WarehouseId { get; set; }
    public string LocationCode { get; set; } = "";
    public bool IsQuarantine { get; set; }
    public bool IsActive { get; set; }
}

public sealed class PurchaseOrder
{
    public int PurchaseOrderId { get; set; }
    public string OrderCode { get; set; } = "";
    public int SupplierId { get; set; }
    public int WarehouseId { get; set; }
    public DateOnly OrderDate { get; set; }
    public string Status { get; set; } = "NEW";
}

public sealed class PurchaseOrderDetail
{
    public int? TransactionUnitId { get; set; }
    public string? UnitLabel { get; set; }
    public decimal? UnitFactor { get; set; }
    public int OrderDetailId { get; set; }
    public int PurchaseOrderId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

public sealed class ImportReceipt
{
    public int ImportId { get; set; }
    public string ImportCode { get; set; } = "";
    public int? PurchaseOrderId { get; set; }
    public int WarehouseId { get; set; }
    public int SupplierId { get; set; }
    public DateTime ImportDate { get; set; }
    public int CreatedBy { get; set; }
    public string Status { get; set; } = "CHECKING";
}

public sealed class ImportDetail
{
    public int ImportDetailId { get; set; }
    public int ImportId { get; set; }
    public int ProductId { get; set; }
    public int? PurchaseOrderId { get; set; }
    public int? OrderDetailId { get; set; }
    public int LocationId { get; set; }
    public int WarehouseId { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
}

public sealed class ImportCheck
{
    public int ImportCheckId { get; set; }
    public int ImportId { get; set; }
    public int CheckedBy { get; set; }
    public DateTime CheckDate { get; set; }
    public string Result { get; set; } = "";
    public string? Note { get; set; }
}

public sealed class ImportCheckDetail
{
    public int ImportCheckDetailId { get; set; }
    public int ImportCheckId { get; set; }
    public int ImportId { get; set; }
    public int ImportDetailId { get; set; }
    public decimal GoodQuantity { get; set; }
    public decimal BadQuantity { get; set; }
    public int? QuarantineLocationId { get; set; }
}

public sealed class StockPosting
{
    public long PostingId { get; set; }
    public int? ImportId { get; set; }
    public int? ExportId { get; set; }
    public int? TransferId { get; set; }
    public int? TransferReceiptId { get; set; }
    public bool IsTransferDispatch { get; set; }
    public DateTime PostedAt { get; set; }
    public int PostedBy { get; set; }
    public int? SalesReturnId { get; set; }
    public int? PurchaseReturnId { get; set; }
    public int? AdjustmentId { get; set; }
    public Guid RequestId { get; set; }
}

