using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace QuanLyKho.Models;

public sealed class CountShortageScope
{
    public int StockCheckId { get; set; }
    public DateTime RequiredAt { get; set; } = DateTime.UtcNow;
}
public sealed class CountShortageCase
{
    public int CaseId { get; set; }
    public string CaseCode { get; set; } = "";
    public int StockCheckId { get; set; }
    public int WarehouseId { get; set; }
    public string Status { get; set; } = "OPEN";
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public int? AssignedTo { get; set; }
    public string? CauseCode { get; set; }
    public string? Findings { get; set; }
    public string? Evidence { get; set; }
    public string? ResolutionCode { get; set; }
    public int? ProposedBy { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public int? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? ReviewNote { get; set; }
    public DateTime? ClosedAt { get; set; }
    public long? PostingId { get; set; }
    [Timestamp] public byte[] Version { get; set; } = [];
}
public sealed class CountShortageLine
{
    public int CaseId { get; set; }
    public int StockCheckDetailId { get; set; }
    public decimal SystemQuantity { get; set; }
    public decimal? ReportedQuantity { get; set; }
    public decimal? ConfirmedQuantity { get; set; }
}
public sealed class CountShortageEvent
{
    public long EventId { get; set; }
    public int CaseId { get; set; }
    public int EmployeeId { get; set; }
    public string Action { get; set; } = "";
    public string Note { get; set; } = "";
    public string? Payload { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
public sealed class CountShortageForm
{
    [Required, StringLength(24)] public string Version { get; set; } = "";
    [StringLength(32)] public string? CauseCode { get; set; }
    [StringLength(2000)] public string? Findings { get; set; }
    [StringLength(1000)] public string? Evidence { get; set; }
    [StringLength(32)] public string? ResolutionCode { get; set; }
}
public sealed record CountShortageSummary(int? CaseId, string? Code, string? Status, int ShortageLines, bool CanEdit);
public sealed record CountShortageListRow(int Id, string Code, int CountId, string CheckCode, string Warehouse,
    string Status, DateTime CreatedAt, string? Owner);
public sealed record CountShortageDisplayLine(int Id, string Product, string Location, decimal SystemQuantity,
    decimal? ReportedQuantity, decimal? ConfirmedQuantity);
public sealed record CountShortageHistory(string Actor, string Action, string Note, DateTime CreatedAt);
public sealed record CountShortageDetails(CountShortageCase Case, StockCheck Check, string Warehouse, string? Owner,
    string? Approver, IReadOnlyList<CountShortageDisplayLine> Lines, IReadOnlyList<CountShortageHistory> History,
    bool SnapshotCurrent, bool CanClaim, bool CanEdit, bool CanReview, bool CanRecall, bool CanReopen, bool CanCancel,
    CountShortageForm Form);

public static class CountShortageLabels
{
    public static readonly IReadOnlyDictionary<string,string> Statuses = new Dictionary<string,string>
    {
        ["OPEN"]="Chờ nhận xác minh",["INVESTIGATING"]="Đang xác minh",["SUBMITTED"]="Chờ quản lý duyệt",
        ["APPROVED"]="Đã duyệt, chờ chốt kiểm kê",["CLOSED"]="Đã hoàn tất",["CANCELLED"]="Đã hủy, cần kiểm kê lại"
    };
    public static readonly IReadOnlyDictionary<string,string> Causes = new Dictionary<string,string>
    {
        ["COUNT_ERROR"]="Đếm nhầm hoặc sai đơn vị",["MISPLACED"]="Hàng để nhầm vị trí",["UNPOSTED_DOCUMENT"]="Chứng từ chưa ghi sổ",
        ["RECEIPT_ERROR"]="Ghi nhận nhập/xuất sai",["DAMAGE"]="Hàng hỏng",["LOSS"]="Thiếu hụt hoặc thất lạc",
        ["UNDETERMINED"]="Chưa xác định được nguyên nhân"
    };
    public static readonly IReadOnlyDictionary<string,string> Resolutions = new Dictionary<string,string>
    {
        ["ADJUST_STOCK"]="Điều chỉnh giảm theo số thực đếm",
        ["COUNT_CORRECTED"]="Đã đối chiếu, không còn thiếu"
    };
    public static string Status(string value) => Statuses.GetValueOrDefault(value,value);
}
