using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace QuanLyKho.Models;

public sealed class Department
{
    public int DepartmentId { get; set; }
    [Required, StringLength(100)] public string DepartmentName { get; set; } = "";
}
public sealed class DepartmentRequest
{
    public int RequestId { get; set; }
    public string RequestCode { get; set; } = "";
    public int DepartmentId { get; set; }
    public int WarehouseId { get; set; }
    public int CreatedByUserId { get; set; }
    public string Purpose { get; set; } = "";
    public string Status { get; set; } = "DRAFT";
    public DateTime CreatedAt { get; set; }
    public int? DepartmentApprovedByUserId { get; set; }
    public int? WarehouseApprovedByUserId { get; set; }
    public byte[] Version { get; set; } = [];
}
public sealed class DepartmentRequestLine
{
    public int LineId { get; set; }
    public int RequestId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
}
public sealed class DepartmentRequestEvent
{
    public long EventId { get; set; }
    public int RequestId { get; set; }
    public int ActorUserId { get; set; }
    public string Action { get; set; } = "";
    public string Note { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
public sealed record RequestOptions(int RequestId,DateOnly? NeededOn,string? Impact,bool WholeOnly,bool AllowAlternative);
public sealed class DepartmentRequestForm
{
    public Guid Attempt {get;set;}=Guid.NewGuid();
    public DateOnly? NeededOn {get;set;}
    [StringLength(250)] public string? Impact {get;set;}
    public bool WholeOnly {get;set;}
    public bool AllowAlternative {get;set;}
    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever] public List<string> CopyWarnings {get;}=[];
    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever] public IReadOnlyDictionary<int,string> Conversions {get;set;}=new Dictionary<int,string>();
    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever] public ReviewDetail[] Review {get;set;}=[];
    public string? Version { get; set; }
    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever] public bool ExcludesTracked {get;set;}
    [Display(Name="Giải trình nếu giữ nguyên số lượng"),StringLength(450)] public string? Explanation {get;set;}
    [Display(Name="Kho cấp hàng"), Range(1,int.MaxValue)] public int WarehouseId { get; set; }
    [Display(Name="Mục đích sử dụng"), Required, StringLength(500)] public string Purpose { get; set; } = "";
    public List<DepartmentLineInput> Lines { get; set; } = [new()];
    public IReadOnlyList<SelectListItem> Warehouses { get; set; } = [];
    public IReadOnlyList<SelectListItem> Products { get; set; } = [];
    public IReadOnlyDictionary<int,string> ProductUnits { get; set; } = new Dictionary<int,string>();
}
public sealed class DepartmentLineInput
{
    public int ProductId { get; set; }
    [Display(Name="Số lượng yêu cầu")] public decimal Quantity { get; set; }
}
public sealed class DepartmentIssueInput
{
    public int LineId { get; set; }
    public int LocationId { get; set; }
    [StringLength(60)] public string? ScannedProduct { get; set; }
    [StringLength(60)] public string? ScannedLocation { get; set; }
    [Display(Name="Số lượng thực cấp")] public decimal Quantity { get; set; }
}
public sealed record DepartmentRequestSummary(int Id,string Code,string Department,string Warehouse,string Purpose,string Status,DateTime CreatedAt);
public sealed record DepartmentLineView(int LineId,int ProductId,string Product,string Unit,decimal Requested,decimal Issued,
    IReadOnlyList<SelectListItem> Locations,bool IsShort)
{
    public IReadOnlyDictionary<string,string> BinCodes {get;init;}=new Dictionary<string,string>();
    public string[] ScanCodes {get;init;}=[];
}
public sealed record DepartmentEventView(string Actor,string Action,string Note,DateTime CreatedAt);
public sealed record DepartmentAllocation(int IssueId,int LineId,decimal Quantity,string LocationCode);
public sealed record DepartmentIssueReceipt(long PostingId,int IssueId,DateTime PostedAt,string Actor)
{
    [System.ComponentModel.DataAnnotations.Schema.NotMapped] public DepartmentAllocation[] Allocations {get;set;}=[];
    [System.ComponentModel.DataAnnotations.Schema.NotMapped] public string? Receiver {get;set;}
    [System.ComponentModel.DataAnnotations.Schema.NotMapped] public DateTime? ReceivedAt {get;set;}
}
public sealed record DepartmentRequestDetails(DepartmentRequest Request,string Department,string Warehouse,string Creator,
    IReadOnlyList<DepartmentLineView> Lines,IReadOnlyList<DepartmentEventView> Events,IReadOnlyList<DepartmentIssueReceipt> Issues,
    bool CanSubmit,bool CanDepartmentApprove,bool CanWarehouseApprove,bool CanIssue,bool CanCancel,Guid IssueRequestId,
    bool CanEdit,bool CanDepartmentCancel,string? RevisionNote,int[] RevisionTargetProductIds,bool CanClose,bool CanReceive,bool HasTracked)
{
    public bool Enhanced {get;init;}
    public bool CanCopy {get;init;}
    public RequestOptions? Preferences {get;init;}
    public bool CanInvestigate {get;init;}
    public bool CanRecall {get;init;}
    public ReviewDetail[] Review {get;init;}=[];
    public ReceiptCase[] Cases {get;init;}=[];
    public LegacyReceipt[] Legacy {get;init;}=[];
}
public static class DepartmentRequestLabels
{
    public static string Status(string status)=>status switch
    { "DRAFT"=>"Nháp","SUBMITTED"=>"Chờ trưởng phòng duyệt","DEPARTMENT_APPROVED"=>"Chờ quản lý kho duyệt",
      "APPROVED"=>"Đã duyệt, chờ cấp","PARTIALLY_ISSUED"=>"Đã cấp một phần, còn chờ","COMPLETED"=>"Đã cấp đủ",
      "CLOSED"=>"Đã đóng phần chưa cấp","REVISION"=>"Cần chỉnh sửa","REJECTED"=>"Đã từ chối","CANCELLED"=>"Đã hủy",_=>status };
}
