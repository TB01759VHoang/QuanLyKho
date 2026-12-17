using System.ComponentModel.DataAnnotations;

namespace QuanLyKho.Models;

public sealed class ReviewInput
{
    public int ProductId {get;set;}
    public bool Selected {get;set;}
    public int? Suggested {get;set;}
    [StringLength(200)]public string? Instruction {get;set;}
}
public sealed record ReviewDetail(long EventId,string Kind,string Note,int WarehouseId,string WarehouseName,
    string Purpose,string? Explanation,int ProductId,string Product,string Unit,decimal Quantity,bool Targeted,decimal? Suggested,string? Instruction);
public sealed record ReceiptCase(int CaseId,int IssueId,int LineId,decimal Expected,decimal Actual,string Reason,
    string Reporter,DateTime ReportedAt,string? Reviewer,string? Resolution);
public sealed record LegacyReceipt(int IssueId,string? Evidence,string? Reviewer);
public sealed record ReviewerOption(int UserId,string UserName,string DepartmentName);
public sealed record DelegateEntry(long DelegationId,string DepartmentName,string UserName,string Reason,DateTime ExpiresAt);
public sealed record ReviewRoster(Department[] Departments,ReviewerOption[] Reviewers,DelegateEntry[] Delegates);
