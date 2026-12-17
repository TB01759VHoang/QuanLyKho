using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed record RequestMetric(int RequestId,string RequestCode,int WarehouseId,DateTime CreatedAt,string Status,decimal Filled,
    int OpenLines,DateTime? LastIssue,DateOnly? NeededOn,long? HeadSeconds,long? ReviewSeconds,long? PickSeconds,int Cases)
{
    public bool Finished=>Status is "COMPLETED" or "CLOSED";
    public bool OnTime=>OpenLines==0&&LastIssue.HasValue&&NeededOn.HasValue&&WarehouseTime.Day(LastIssue.Value)<=NeededOn.Value;
}
public sealed record MetricPage(DateOnly From,DateOnly To,Warehouse[] Stores,int WarehouseId,RequestMetric[] Items);
public sealed partial class DepartmentRequestsController
{
    private Task<bool> HasMetrics(CancellationToken ct)=>db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.RequestPerformance') IS NOT NULL").AnyAsync(ct);
    [HttpGet,Authorize(Policy=Access.DepartmentWarehouseApprove)]
    public async Task<IActionResult> Performance(int? warehouseId,DateOnly? from,DateOnly? to,CancellationToken ct)
    {
        if(!await HasMetrics(ct))return NotFound();
        var end=to??WarehouseTime.Today;
        var start=from??end.AddDays(-Math.Min(29,end.DayNumber));
        if(!ModelState.IsValid||start>end||end.DayNumber-start.DayNumber>365)return BadRequest("Chọn khoảng hợp lệ, tối đa 366 ngày.");
        int[] ids=Access.AssignedWarehouses(User);bool all=User.IsInRole(Access.Admin);
        var stores=await db.Warehouses.AsNoTracking().Where(w=>all||ids.Contains(w.WarehouseId)).OrderBy(w=>w.WarehouseCode).ToArrayAsync(ct);
        int wh=warehouseId??stores.FirstOrDefault()?.WarehouseId??0;
        if(!stores.Any(w=>w.WarehouseId==wh))return Forbid();
        var items=await db.Database.SqlQuery<RequestMetric>($"""
            SELECT RequestId,RequestCode,WarehouseId,CreatedAt,Status,Filled,OpenLines,LastIssue,NeededOn,HeadSeconds,ReviewSeconds,PickSeconds,Cases
            FROM dbo.RequestPerformance WHERE WarehouseId={wh} AND CreatedAt>={WarehouseTime.StartUtc(start)} AND CreatedAt<{WarehouseTime.EndUtc(end)}
            ORDER BY CreatedAt DESC,RequestId DESC
            """).ToArrayAsync(ct);
        return View(new MetricPage(start,end,stores,wh,items));
    }

    [HttpPost,Authorize(Roles=Access.Admin)]
    public async Task<IActionResult> Sample(int id,string reason,bool restore,CancellationToken ct)
    {
        if(!ModelState.IsValid||string.IsNullOrWhiteSpace(reason)||reason.Length>250||!await HasMetrics(ct))return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        int actor=ActorId;
        int count=restore?await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.RequestSamples WHERE RequestId={id}",ct):
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.RequestSamples(RequestId,Reason,Actor)
                SELECT RequestId,{reason.Trim()},{actor} FROM dbo.DepartmentRequests WHERE RequestId={id}
                  AND NOT EXISTS(SELECT 1 FROM dbo.RequestSamples WHERE RequestId={id})
                """,ct);
        if(count!=1)return Conflict();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
            VALUES({actor},{(restore?"RESTORE_METRIC":"TEST_SAMPLE")},'DepartmentRequests',{id.ToString()},{reason.Trim()},SYSUTCDATETIME())
            """,ct);
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Details),new{id});
    }
}
