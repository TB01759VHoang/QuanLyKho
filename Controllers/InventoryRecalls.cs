using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using System.Security.Claims;
using System.Data;

namespace QuanLyKho.Controllers;

public sealed record RecallPlace(int TaskId,int RecallId,int WarehouseId,string WarehouseName,string Code,string LotCode,string Reference,string Place,
    decimal Quantity,decimal Recovered,decimal Consumed,string? Evidence,DateTime? ClosedAt);

public sealed partial class InventoryController
{
    private Task<bool> RecallReady(CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.LotRecalls') IS NOT NULL").AnyAsync(ct);

    [HttpGet]
    public async Task<IActionResult> Recalls(CancellationToken ct)
    {
        if(!await RecallReady(ct))return NotFound();
        var scope=Access.AssignedWarehouses(User);
        bool all=User.IsInRole(Access.Admin);
        var cases=await db.Database.SqlQueryRaw<RecallPlace>("""
            SELECT c.TaskId,c.RecallId,c.WarehouseId,w.WarehouseName,p.ProductCode Code,l.LotCode,r.Reference,c.Place,
                c.Quantity,c.Recovered,c.Consumed,c.Evidence,r.ClosedAt
            FROM dbo.RecallWork c JOIN dbo.LotRecalls r ON r.RecallId=c.RecallId JOIN dbo.InventoryLots l ON l.LotId=r.LotId
            JOIN dbo.Products p ON p.ProductId=l.ProductId JOIN dbo.Warehouses w ON w.WarehouseId=c.WarehouseId
            """).Where(c=>all||scope.Contains(c.WarehouseId)).OrderByDescending(c=>c.RecallId).ThenBy(c=>c.TaskId).ToArrayAsync(ct);
        return View(cases);
    }

    [HttpPost,Authorize(Roles=Access.Admin)]
    public async Task<IActionResult> Recall(string product,string lot,string reference,CancellationToken ct)
    {
        if(!await RecallReady(ct))return NotFound();
        if(!ModelState.IsValid||string.IsNullOrWhiteSpace(product)||string.IsNullOrWhiteSpace(lot)||string.IsNullOrWhiteSpace(reference)||reference.Length>250)return BadRequest();
        var actor=int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        var matches=await db.Database.SqlQuery<int>($"""
            SELECT l.LotId AS Value FROM dbo.InventoryLots l JOIN dbo.Products p ON p.ProductId=l.ProductId
            WHERE p.ProductCode={product.Trim()} AND l.LotCode={lot.Trim()} AND l.IsVerified=1
              AND NOT EXISTS(SELECT 1 FROM dbo.LotRecalls r WHERE r.LotId=l.LotId)
            """).ToListAsync(ct);
        if(matches.Count!=1)return Conflict("Kiểm tra mã sản phẩm, lô đã xác minh và hồ sơ đã mở.");
        int key=matches.Single();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.LotRecalls(LotId,Actor,Reference) VALUES({key},{actor},{reference.Trim()});
            DECLARE @id int=SCOPE_IDENTITY();
            INSERT dbo.RecallWork(RecallId,WarehouseId,Place,Quantity)
            SELECT @id,b.WarehouseId,CONCAT(N'Ô ',l.LocationCode),b.Quantity FROM dbo.StockLotBalances b
              JOIN dbo.WarehouseLocations l ON l.LocationId=b.LocationId WHERE b.LotId={key} AND b.Quantity>0
            UNION ALL
            SELECT @id,t.ToWarehouseId,CONCAT(N'Đang chuyển · ',s.TransferCode),t.Pending FROM dbo.LotTransferTransit t
              JOIN dbo.StockTransfers s ON s.TransferId=t.TransferId WHERE t.LotId={key} AND t.Pending>0
            UNION ALL
            SELECT @id,e.WarehouseId,CONCAT(N'Xuất cho khách · ',doc.ExportCode),e.Quantity-ISNULL(b.Amount,0)
              FROM (SELECT WarehouseId,ExportId,PostingId,ExportDetailId,LotId,SUM(Quantity) Quantity
                    FROM dbo.ExportLotPostingLines WHERE LotId={key}
                    GROUP BY WarehouseId,ExportId,PostingId,ExportDetailId,LotId) e JOIN dbo.ExportReceipts doc ON doc.ExportId=e.ExportId
              OUTER APPLY(SELECT SUM(v.Quantity) Amount FROM dbo.SalesReturnLotPostingLines v
                 WHERE v.SourcePostingId=e.PostingId AND v.SourceExportDetailId=e.ExportDetailId AND v.LotId=e.LotId) b
              WHERE e.LotId={key} AND e.Quantity>ISNULL(b.Amount,0)
            """,ct);
        if(!await db.Database.SqlQuery<int>($"SELECT c.TaskId AS Value FROM dbo.RecallWork c JOIN dbo.LotRecalls r ON c.RecallId=r.RecallId WHERE r.LotId={key}").AnyAsync(ct))
            return Conflict("Chưa có lượng cần truy vết trên lô này.");
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Recalls));
    }

    [HttpPost,Authorize(Policy=Access.ApproveCount)]
    public async Task<IActionResult> Reconcile(int id,decimal recovered,decimal consumed,string evidence,CancellationToken ct)
    {
        if(!ModelState.IsValid||!InputNumbers.IsWhole(recovered)||!InputNumbers.IsWhole(consumed)||recovered<0||consumed<0||
           string.IsNullOrWhiteSpace(evidence)||evidence.Length>250||!await RecallReady(ct))return BadRequest();
        int actor=int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        var warehouse=await db.Database.SqlQuery<int>($"SELECT WarehouseId AS Value FROM dbo.RecallWork WHERE TaskId={id}").SingleOrDefaultAsync(ct);
        if(!Access.CanAccess(User,warehouse))return Forbid();
        int updated=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.RecallWork SET Recovered={recovered},Consumed={consumed},ConfirmedBy={actor},Evidence={evidence.Trim()},ConfirmedAt=SYSUTCDATETIME()
            WHERE TaskId={id} AND Recovered<={recovered} AND Consumed<={consumed}
              AND Recovered+Consumed<Quantity AND {recovered}+{consumed}<=Quantity
            """,ct);
        if(updated!=1)return Conflict("Đã chốt hoặc tổng vượt lượng cần đối chiếu.");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE r SET ClosedAt=SYSUTCDATETIME(),ClosedBy={actor} FROM dbo.LotRecalls r JOIN dbo.RecallWork t ON r.RecallId=t.RecallId
            WHERE t.TaskId={id} AND NOT EXISTS(SELECT 1 FROM dbo.RecallWork w WHERE w.RecallId=r.RecallId AND w.Quantity>w.Recovered+w.Consumed)
            """,ct);
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Recalls));
    }
}
