using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace QuanLyKho.Models;

public sealed class TransferForm
{
    [BindNever] public int EditId { get; set; }
    public string? Version { get; set; }
    [Required, StringLength(30), Display(Name = "Mã chuyển kho")] public string Code { get; set; } = "";
    [Range(1, int.MaxValue), Display(Name = "Kho nguồn")] public int FromWarehouseId { get; set; }
    [Range(1, int.MaxValue), Display(Name = "Kho đích")] public int ToWarehouseId { get; set; }
    public List<TransferLineInput> Lines { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Warehouses { get; set; } = [];
    [BindNever] public IReadOnlyList<TransferStockChoice> Stock { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Destinations { get; set; } = [];
}

public sealed class TransferLineInput
{
    public int StockId { get; set; }
    public int ToLocationId { get; set; }
    [Quantity, Display(Name = "Số lượng")] public decimal Quantity { get; set; }
}

public sealed record TransferStockChoice(int StockId, int LocationId, int ProductId, string Label, decimal Quantity);
public sealed record TransferSummary(int Id, string Code, string From, string To, string Status, DateTime? DispatchedAt, decimal Pending);
public sealed record TransferLineSummary(int Id, string Product, string From, string To, decimal Quantity,
    decimal Received, decimal Pending, decimal Lost);
public sealed record TransferReceiptSummary(long PostingId, string Employee, DateTime PostedAt, string? Note,
    decimal Received, decimal Lost);
public sealed record TransferDetails(StockTransfer Transfer, string From, string To, IReadOnlyList<TransferLineSummary> Lines,
    long? PostingId, Guid RequestId, DateTime? DispatchedAt, IReadOnlyList<TransferReceiptSummary> Receipts);
public sealed class TransferReceiveForm
{
    public Guid RequestId { get; set; }
    [StringLength(250)] public string? Note { get; set; }
    public List<TransferArrivalInput> Lines { get; set; } = [];
}
public sealed class TransferArrivalInput
{
    public int LineId { get; set; }
    [Quantity] public decimal Quantity { get; set; }
    [Quantity] public decimal LostQuantity { get; set; }
}

public sealed class ReturnForm
{
    public int? Trip {get;set;}
    [BindNever] public int EditId { get; set; }
    public string? Version { get; set; }
    [Required, StringLength(30), Display(Name = "Mã phiếu trả")] public string Code { get; set; } = "";
    [StringLength(250), Display(Name = "Lý do trả")] public string? Reason { get; set; }
    public List<ReturnLineInput> Lines { get; set; } = [];
    [BindNever] public string Kind { get; set; } = "";
    [BindNever] public int SourceId { get; set; }
    [BindNever] public string SourceCode { get; set; } = "";
    [BindNever] public int WarehouseId { get; set; }
    [BindNever] public IReadOnlyList<ReturnSourceLine> SourceLines { get; set; } = [];
    [BindNever] public IReadOnlyList<ReturnLocation> Locations { get; set; } = [];
}

public sealed class ReturnLineInput
{
    public int SourceLineId { get; set; }
    public int LocationId { get; set; }
    [Quantity, Display(Name = "Số lượng")] public decimal Quantity { get; set; }
    public string Condition { get; set; } = "GOOD";
}

public sealed record ReturnSourceLine(int Id, int ProductId, string Product, decimal OriginalQuantity, decimal Returned, int? RequiredLocationId = null);
public sealed record ReturnLocation(int Id, string Code, bool IsQuarantine);
public sealed record ReturnSummary(int Id, string Code, string Warehouse, DateTime Date, string Status);
public sealed record ReturnSource(int Id, string Code);
public sealed record ReturnedLine(string Product, string Location, decimal Quantity, string Condition);
public sealed record ReturnDetailsModel(string Kind, int Id, string Code, int WarehouseId, string Warehouse, int SourceId,
    string Status, string? Reason, IReadOnlyList<ReturnedLine> Lines, long? PostingId, Guid RequestId)
{
    public bool ShowCustomerLotDraft { get; init; }
    public CustomerReturnLotDraftPage? CustomerLotDraft { get; init; }
    public string? CustomerLotDraftNotice { get; init; }
    public bool ShowSupplierLotDraft { get; init; }
    public SupplierReturnLotDraftPage? SupplierLotDraft { get; init; }
    public string? SupplierLotDraftNotice { get; init; }
}

public sealed record CustomerReturnLotDraftPage(string SourceVersion,int Revision,string? SavedSourceVersion,
    IReadOnlyList<CustomerReturnLotInput> CurrentAllocations,IReadOnlyList<CustomerReturnLotSource> Sources,
    IReadOnlyList<CustomerReturnLotOrigin> Origins)
{
    public bool HasSavedDraft=>Revision>0;
    public bool SavedDraftIsStale=>SavedSourceVersion is not null&&!string.Equals(SavedSourceVersion,SourceVersion,StringComparison.OrdinalIgnoreCase);
}

public sealed class CustomerReturnLotDraftForm
{
    public Guid RequestId { get; set; }
    [Range(0,int.MaxValue,ErrorMessage="Phiên bản phân bổ không hợp lệ.")] public int ExpectedRevision { get; set; }
    [Required,StringLength(64,MinimumLength=64),RegularExpression("^[0-9a-fA-F]{64}$",ErrorMessage="Phiên bản nguồn không hợp lệ.")]
    public string ExpectedSourceVersion { get; set; } = "";
    [Required,MinLength(1),MaxLength(500)] public List<CustomerReturnLotDraftLineForm> Lines { get; set; } = [];
}

public sealed class CustomerReturnLotDraftLineForm
{
    [Range(1,int.MaxValue)] public int ReturnDetailId { get; set; }
    [Range(1,long.MaxValue)] public long SourcePostingId { get; set; }
    [Range(1,int.MaxValue)] public int LotId { get; set; }
    [Quantity] public decimal Quantity { get; set; }
}

public sealed record SupplierReturnLotDraftPage(string SourceVersion,string PolicyVersion,int Revision,
    string? SavedSourceVersion,string? SavedPolicyVersion,DateOnly? SavedWarehouseDate,DateOnly WarehouseDate,
    IReadOnlyList<SupplierReturnLotInput> CurrentAllocations,IReadOnlyList<SupplierReturnLotSource> Sources,
    IReadOnlyList<SupplierReturnLotReceipt> Receipts,IReadOnlyList<SupplierReturnLotOrigin> Origins,
    IReadOnlyList<SupplierReturnLotBalance> Balances,IReadOnlyDictionary<int,decimal> ProtectedHeld)
{
    public bool HasSavedDraft=>Revision>0;
    public bool SavedDraftIsStale=>HasSavedDraft&&(!string.Equals(SavedSourceVersion,SourceVersion,StringComparison.OrdinalIgnoreCase)
        ||!string.Equals(SavedPolicyVersion,PolicyVersion,StringComparison.OrdinalIgnoreCase)||SavedWarehouseDate!=WarehouseDate
        ||CurrentAllocations.Any(allocation=>
        {
            var source=Sources.FirstOrDefault(row=>row.PurchaseReturnDetailId==allocation.PurchaseReturnDetailId);
            var balance=source is null?null:Balances.FirstOrDefault(row=>row.Lot.ProductId==source.ProductId
                &&row.Lot.LocationId==source.LocationId&&row.Lot.LotId==allocation.LotId);
            return balance is null||!string.Equals(balance.BalanceVersion,allocation.ExpectedBalanceVersion,StringComparison.OrdinalIgnoreCase);
        }));
}

public sealed class SupplierReturnLotDraftForm
{
    public Guid RequestId { get; set; }
    [Range(0,int.MaxValue,ErrorMessage="Phiên bản phân bổ không hợp lệ.")] public int ExpectedRevision { get; set; }
    [Required,StringLength(64,MinimumLength=64),RegularExpression("^[0-9a-fA-F]{64}$",ErrorMessage="Phiên bản nguồn không hợp lệ.")]
    public string ExpectedSourceVersion { get; set; } = "";
    [Required,StringLength(16,MinimumLength=16),RegularExpression("^[0-9a-fA-F]{16}$",ErrorMessage="Phiên bản chính sách không hợp lệ.")]
    public string ExpectedPolicyVersion { get; set; } = "";
    [Required] public DateOnly ExpectedWarehouseDate { get; set; }
    [Required,MinLength(1),MaxLength(500)] public List<SupplierReturnLotDraftLineForm> Lines { get; set; } = [];
}

public sealed class SupplierReturnLotDraftLineForm
{
    [Range(1,int.MaxValue)] public int PurchaseReturnDetailId { get; set; }
    [Range(1,long.MaxValue)] public long SourcePostingId { get; set; }
    [Range(1,int.MaxValue)] public int LotId { get; set; }
    [Quantity] public decimal Quantity { get; set; }
    public string ExpectedBalanceVersion { get; set; } = "";
}

public sealed class CountForm
{
    public bool Blind {get;set;}
    [BindNever] public CountStaff[] Staff {get;set;}=[];
    [BindNever] public bool HasIndependentTeam {get;set;}
    [Required, StringLength(30), Display(Name = "Mã kiểm kê")] public string Code { get; set; } = "";
    [Range(1, int.MaxValue), Display(Name = "Kho kiểm kê")] public int WarehouseId { get; set; }
    public string Snapshot { get; set; } = "";
    public List<CountLineInput> Lines { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Warehouses { get; set; } = [];
    [BindNever] public IReadOnlyList<CountSource> Sources { get; set; } = [];
}

public sealed class CountLineInput
{
    public int StockId { get; set; }
    [Quantity, Display(Name = "Số thực tế")] public decimal? ActualQuantity { get; set; }
}

public sealed record CountSource(int StockId, int ProductId, int LocationId, string Product, string Location, decimal Quantity, DateTime? StockVersion = null);
public sealed record CountSnapshot(int WarehouseId,List<CountSource> Sources,bool Blind=false);
public sealed record CountStaff(int EmployeeId,string Name,bool Counter,bool Reviewer);
public sealed record CountMovement(string Code,string Location,decimal Before,decimal? Current,DateTime? ChangedAt);
public sealed record CountSummary(int Id, string Code, string Warehouse, DateOnly Date, string Status);
public sealed record CountedLine(int Id, string Product, string Location, decimal SystemQuantity, decimal? ActualQuantity);
public sealed record CountDetails(StockCheck Check, string Warehouse, IReadOnlyList<CountedLine> Lines, StockAdjustment? Adjustment, long? PostingId, Guid RequestId,
    CountReviewSummary? Review = null, CountShortageSummary? Shortage = null)
{
    public CountMovement[] Changes {get;init;}=[];
    public string ApprovalVersion { get; init; } = "";
}
public sealed record CountReviewLine(int Id, string Product, string Location, decimal FirstQuantity,
    string? FirstCounter, DateTime? FirstRecordedAt, decimal? RecountQuantity, string? RecountCounter, DateTime? RecountRecordedAt,
    bool Required, bool CanRecount);
public sealed record CountReviewSummary(IReadOnlyList<CountReviewLine> Lines, IReadOnlyList<CountStockGap> Shortages, string? Approver,
    IReadOnlyList<CountRelatedOrder> Orders);
public sealed record CountRelatedOrder(int SalesOrderId, string Code, decimal Held, string? Owner,
    int? AssignedEmployeeId, string? Resolution);
public sealed record CountStockGap(int ProductId, string ProductCode, decimal AfterFirstCount, decimal AfterRecount);




