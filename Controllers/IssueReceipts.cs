using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using System.Security.Claims;
namespace QuanLyKho.Controllers;
public sealed record OwnReceipt(long PostingId,int RequestId,string RequestCode,string WarehouseCode,DateTime PostedAt,Guid Attempt);
public sealed partial class DepartmentRequestsController
{
    private Task<bool> CanClaim(CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.ReadAssignments') IS NOT NULL").AnyAsync(ct);
    [HttpPost]
    public async Task<IActionResult> ClaimReview(int id,CancellationToken ct)
    {
        if(!await CanClaim(ct))return NotFound();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var me=ActorId;
        int rows=await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE a FROM dbo.ReadAssignments a JOIN dbo.DepartmentRequests r ON r.RequestId=a.RequestId
            JOIN dbo.ReviewerWork v ON v.RequestId=a.RequestId AND v.UserId={me}
            WHERE a.RequestId={id} AND (a.Stage<>r.Status OR a.ClaimedAt<=DATEADD(minute,-30,SYSUTCDATETIME())
              OR EXISTS(SELECT 1 FROM dbo.DepartmentRequestEvents e WHERE e.RequestId=a.RequestId AND e.CreatedAt>a.ClaimedAt));
            INSERT dbo.ReadAssignments(RequestId,Actor,Stage)
            SELECT r.RequestId,{me},r.Status FROM dbo.DepartmentRequests r JOIN dbo.ReviewerWork v ON v.RequestId=r.RequestId
            WHERE r.RequestId={id} AND v.UserId={me} AND NOT EXISTS(SELECT 1 FROM dbo.ReadAssignments WITH(UPDLOCK,HOLDLOCK)
                WHERE RequestId={id} AND Stage=r.Status AND ClaimedAt>DATEADD(minute,-30,SYSUTCDATETIME()))
            """,ct);
        await tx.CommitAsync(ct);
        if(rows!=1)TempData["Error"]="Phiếu đã đổi hoặc đã có người nhận xem xét.";
        return RedirectToAction(nameof(Details),new{id});
    }
    private int ActorId=>int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private string NoteKey(int id)=>$"unsent-{ActorId}-{id}";
    private IQueryable<OwnReceipt> MyReceipts()=>db.Database.SqlQuery<OwnReceipt>($"""
        SELECT p.PostingId,r.RequestId,r.RequestCode,w.WarehouseCode,p.PostedAt,d.RequestId Attempt
        FROM dbo.DepartmentIssues d JOIN dbo.StockPostings p ON p.DepartmentIssueId=d.IssueId
        JOIN dbo.DepartmentRequests r ON r.RequestId=d.DepartmentRequestId JOIN dbo.Warehouses w ON w.WarehouseId=r.WarehouseId
        WHERE d.ActorUserId={ActorId}
        """);
    [HttpGet,Authorize(Policy=Access.DepartmentIssue),ResponseCache(Location=ResponseCacheLocation.None,NoStore=true)]
    public async Task<IActionResult> Receipts(string? code,CancellationToken ct)
    {
        var q=MyReceipts();
        if(!string.IsNullOrWhiteSpace(code))q=q.Where(r=>r.RequestCode==code.Trim());
        ViewData["Code"]=code;
        return View(await q.OrderByDescending(r=>r.PostingId).Take(100).ToArrayAsync(ct));
    }
}
