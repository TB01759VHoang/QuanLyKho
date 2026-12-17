using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using QuanLyKho.Models;
namespace QuanLyKho.Data;

public sealed record ReceiptAction(int CaseId,string? Decision,int? Replacement,bool Photo);
public sealed record ReceiptPhoto(byte[] Bytes,string FileType);
public sealed partial class DepartmentRequestService
{
    public Task<bool> HasDecisions(CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.ReceiptActions') IS NOT NULL").AnyAsync(ct);

    public Task<ReceiptAction[]> ActionsFor(int id,CancellationToken ct)=>db.Database.SqlQuery<ReceiptAction>($"""
        SELECT c.CaseId,a.Decision,a.Replacement,CONVERT(bit,CASE WHEN f.CaseId IS NULL THEN 0 ELSE 1 END) Photo
        FROM dbo.DepartmentReceiptCases c JOIN dbo.DepartmentIssues i ON i.IssueId=c.IssueId
        LEFT JOIN dbo.ReceiptActions a ON a.CaseId=c.CaseId LEFT JOIN dbo.ReceiptPhotos f ON f.CaseId=c.CaseId
        WHERE i.DepartmentRequestId={id}
        """).ToArrayAsync(ct);

    private sealed record ReplacementLimit(int OwnerId,int DepartmentId,int WarehouseId,int ProductId,decimal Quantity,string Code,int? Replacement);
    private IQueryable<ReplacementLimit> Compensation(int? replacement,int? caseId)=>db.Database.SqlQuery<ReplacementLimit>($"""
        SELECT o.OwnerId,r.DepartmentId,r.WarehouseId,l.ProductId,c.Expected-c.Actual Quantity,r.RequestCode Code,a.Replacement
        FROM dbo.ReceiptActions a WITH(UPDLOCK,HOLDLOCK) JOIN dbo.DepartmentReceiptCases c ON c.CaseId=a.CaseId
        JOIN dbo.DepartmentRequestLines l ON l.LineId=c.LineId JOIN dbo.DepartmentRequests r ON r.RequestId=l.RequestId
        JOIN dbo.DepartmentOwners o ON o.RequestId=r.RequestId
        WHERE a.Decision='REPLACE' AND (a.CaseId={caseId} OR a.Replacement={replacement})
        """);
    public async Task<int> ReplaceAsync(ClaimsPrincipal user,int caseId,CancellationToken ct)
    {
        if(!Access.Can(user,Access.DepartmentCreate)||!await HasDecisions(ct))throw new UnauthorizedAccessException();
        var actor=await ActorAsync(user,ct);
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var v=await Compensation(null,caseId).SingleOrDefaultAsync(ct);
        if(v==null||actor.UserId!=v.OwnerId||actor.DepartmentId!=v.DepartmentId)throw new UnauthorizedAccessException();
        if(v.Replacement.HasValue)return v.Replacement.Value;
        int made=await CreateInsideAsync(user,new DepartmentRequestForm{
            WarehouseId=v.WarehouseId,Purpose=$"Cấp bù theo biên bản #{caseId} của {v.Code}",
            Lines=[new(){ProductId=v.ProductId,Quantity=v.Quantity}]},true,ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.ReceiptActions SET Replacement={made} WHERE CaseId={caseId}",ct);
        await tx.CommitAsync(ct);
        return made;
    }
}
