using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class SalesController
{
    [HttpGet, Authorize(Policy = Access.SalesStock)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Availability(int warehouseId, int productId, CancellationToken ct)
    {
        if (!Access.CanAccess(User, warehouseId)) return Forbid();
        if (!await db.Warehouses.AnyAsync(w => w.WarehouseId == warehouseId && w.IsActive, ct) ||
            !await db.Products.AnyAsync(p => p.ProductId == productId && p.IsActive, ct))
            return NotFound();

        decimal quantity = await db.Database.SqlQuery<decimal>($"""
            SELECT Available AS Value FROM dbo.SalesAvailability
            WHERE WarehouseId={warehouseId} AND ProductId={productId}
            """).SingleOrDefaultAsync(ct);
        return Json(new { quantity, reservedOnApproval = await SalesStockModeAsync(warehouseId, ct) == 1 });
    }

    [HttpPost, Authorize(Policy = Access.ApproveSales)]
    public async Task<IActionResult> Approve(int id, string? version, CancellationToken ct)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock", ct);
            var order = await LockOrderAsync(id, ct);
            if (order is null) return NotFound();
            if (!Access.CanAccess(User, order.WarehouseId)) return Forbid();
            if (order.Status != "NEW") return RedirectToAction(nameof(Details), new { id });

            var lines = await db.SalesOrderDetails.AsNoTracking().Where(row => row.SalesOrderId == id)
                .OrderBy(row => row.SalesOrderDetailId).ToArrayAsync(ct);
            string expected=DraftVersion.For(order,lines);
            if(await HasDecisions(ct))
            {
                var policy=await Policy(id,expected,ct);
                expected=policy.Version;
                if(policy.Discounts.Length>0)
                {
                    var price=policy.History.FirstOrDefault(c=>c.Kind=="PRICE"&&c.Snapshot==policy.Signature);
                    if(price==null||!Access.Can(User,Access.SalesPrices)||price.RequestedBy==CurrentUserId||order.CreatedByUserId==CurrentUserId)
                        return OrderError(id,"Đơn giảm giá cần lý do và người duyệt giá độc lập.");
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.SalesDecisions SET Accepted=1,DecidedAt=SYSUTCDATETIME(),DecidedBy={CurrentUserId} WHERE DecisionId={price.DecisionId}",ct);
                }
            }
            if (version != expected || lines.Length == 0)
                return OrderError(id, "Nội dung đơn đã thay đổi. Hãy kiểm tra lại trước khi duyệt.");

            int[] productIds = lines.Select(line => line.ProductId).Distinct().ToArray();
            if (await db.Products.AnyAsync(row => productIds.Contains(row.ProductId) && row.ListPrice == null, ct))
                return OrderError(id, "Có sản phẩm chưa có giá niêm yết. Hãy cập nhật danh mục trước khi duyệt.");
            if (await db.Database.SqlQuery<int>($"""
                SELECT TOP(1) ProductId AS Value FROM dbo.WarehouseCountShortages
                WHERE WarehouseId={order.WarehouseId} AND AfterRecount<0
                AND ProductId IN (SELECT ProductId FROM dbo.SalesOrderDetails WHERE SalesOrderId={id})
                """).AnyAsync(ct))
                return OrderError(id, "Kho đang xử lý chênh lệch kiểm kê cho sản phẩm trên đơn.");
            byte mode = await SalesStockModeAsync(order.WarehouseId, ct);
            if (mode == 2) return OrderError(id, "Kho đang tạm dừng duyệt đơn bán mới.");
            if (mode == 1)
            {
                var shortages = await db.Database.SqlQuery<string>($"""
                    SELECT p.ProductCode AS Value
                    FROM dbo.SalesOrderDetails d JOIN dbo.Products p ON p.ProductId=d.ProductId
                    LEFT JOIN dbo.SalesAvailability a ON a.ProductId=p.ProductId AND a.WarehouseId={order.WarehouseId}
                    WHERE d.SalesOrderId={id}
                    GROUP BY p.ProductCode,a.Available
                    HAVING SUM(d.Quantity)>COALESCE(a.Available,0)
                    """).ToListAsync(ct);
                if (shortages.Count > 0) return OrderError(id, "Không đủ hàng có thể bán cho " + string.Join(", ", shortages) + ".");
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.SalesReservations(SalesOrderDetailId,Held,ReservedByUserId)
                    SELECT SalesOrderDetailId,Quantity,{CurrentUserId} FROM dbo.SalesOrderDetails WHERE SalesOrderId={id}
                    """, ct);
            }

            order.Status = "APPROVED";
            order.ApprovedByUserId = CurrentUserId;
            order.ApprovedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            TempData["Success"] = mode == 1 ? "Đã duyệt và giữ hàng cho đơn bán." : "Đã duyệt đơn bán.";
        }
        catch (SqlException error) when (error.Number is 51102 or 1205)
        {
            return OrderError(id, StockPostingService.MessageFor(error));
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Policy = Access.ApproveSales)]
    public async Task<IActionResult> Release(int id, string? reason, CancellationToken ct)
    {
        reason = reason?.Trim();
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock", ct);
            var order = await LockOrderAsync(id, ct);
            if (order is null) return NotFound();
            if (!Access.CanAccess(User, order.WarehouseId)) return Forbid();
            if (order.Status is not ("APPROVED" or "PREPARING")) return RedirectToAction(nameof(Details), new { id });
            if (string.IsNullOrEmpty(reason) || reason.Length > 250)
                return OrderError(id, "Nhập lý do hủy phần chưa xuất, tối đa 250 ký tự.");
            if (await db.ExportReceipts.AnyAsync(e => e.SalesOrderId == id && (e.Status == "NEW" || e.Status == "APPROVED"), ct))
                return OrderError(id, "Hãy hủy hoặc ghi sổ phiếu xuất đang mở trước.");

            if (!await db.Set<SalesLineProgress>().AnyAsync(
                line => line.SalesOrderId == id && line.Quantity > line.Exported + line.Cancelled, ct))
                return OrderError(id, "Đơn không còn lượng chưa xuất để hủy.");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE r SET Held=0, Cancelled=p.Quantity-p.Exported,
                    ReleasedAt=SYSUTCDATETIME(), ReleasedByUserId={CurrentUserId}, ReleaseReason={reason}
                FROM dbo.SalesReservations r JOIN dbo.SalesLineProgress p ON p.SalesOrderDetailId=r.SalesOrderDetailId
                WHERE p.SalesOrderId={id} AND p.Quantity>p.Exported+p.Cancelled;

                INSERT dbo.SalesReservations(SalesOrderDetailId,Held,Cancelled,ReleasedAt,ReleasedByUserId,ReleaseReason)
                SELECT p.SalesOrderDetailId,0,p.Quantity-p.Exported,SYSUTCDATETIME(),{CurrentUserId},{reason}
                FROM dbo.SalesUnreservedLines p WHERE p.SalesOrderId={id};
                """, ct);

            order.Status = "CANCELLED";
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            TempData["Success"] = "Đã hủy phần chưa xuất. Hàng đã xuất vẫn có thể tiếp tục giao.";
        }
        catch (SqlException error) when (error.Number is 51102 or 1205)
        {
            return OrderError(id, StockPostingService.MessageFor(error));
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    private Task<SalesOrder?> LockOrderAsync(int id, CancellationToken ct) =>
        db.SalesOrders.FromSqlInterpolated($"SELECT * FROM dbo.SalesOrders WITH (UPDLOCK,HOLDLOCK) WHERE SalesOrderId={id}")
            .SingleOrDefaultAsync(ct);

    private Task<byte> SalesStockModeAsync(int warehouseId, CancellationToken ct) =>
        db.Database.SqlQuery<byte>($"""
            SELECT COALESCE(o.ReservationMode,s.Mode) AS Value FROM dbo.SalesReservationSettings s
            LEFT JOIN dbo.WarehouseOperations o ON o.WarehouseId={warehouseId}
            WHERE s.Id=1
            """).SingleAsync(ct);

    private IActionResult OrderError(int id, string message)
    {
        TempData["Error"] = message;
        return RedirectToAction(nameof(Details), new { id });
    }
}

