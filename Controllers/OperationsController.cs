using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Roles = Access.Admin)]
public sealed partial class OperationsController(WarehouseDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var warehouses = await db.Database.SqlQuery<WarehouseOperationRow>($"""
            SELECT w.WarehouseId, w.WarehouseCode, w.WarehouseName,
                   COALESCE(o.ReservationMode,s.Mode) ReservationMode,
                   COALESCE(o.RecountEnabled,CONVERT(bit,0)) RecountEnabled
            FROM dbo.Warehouses w
            CROSS JOIN dbo.SalesReservationSettings s
            LEFT JOIN dbo.WarehouseOperations o ON o.WarehouseId=w.WarehouseId
            WHERE w.IsActive=1 AND s.Id=1
            ORDER BY w.WarehouseCode
            """).ToListAsync(ct);
        var shortages = await db.Database.SqlQuery<WarehouseReservationGap>($"""
            SELECT p.WarehouseId, w.WarehouseCode, i.ProductCode,
                   CAST(SUM(p.Pending) AS decimal(28,2)) Demand,
                   CAST(COALESCE(a.Available,0) AS decimal(28,2)) Available
            FROM dbo.SalesUnreservedLines p
            JOIN dbo.Products i ON i.ProductId=p.ProductId
            JOIN dbo.Warehouses w ON w.WarehouseId=p.WarehouseId
            LEFT JOIN dbo.SalesAvailability a ON a.WarehouseId=p.WarehouseId AND a.ProductId=p.ProductId
            WHERE w.IsActive=1
            GROUP BY p.WarehouseId,w.WarehouseCode,i.ProductCode,a.Available
            HAVING SUM(p.Pending)>COALESCE(a.Available,0)
            """).ToListAsync(ct);
        var sources=await db.Database.SqlQueryRaw<ReservationSource>("""
            SELECT p.WarehouseId,i.ProductCode,p.SalesOrderId,s.OrderCode,p.Pending
            FROM dbo.SalesUnreservedLines p JOIN dbo.Products i ON i.ProductId=p.ProductId
            JOIN dbo.SalesOrders s ON s.SalesOrderId=p.SalesOrderId ORDER BY s.OrderDate,s.SalesOrderId
            """).ToArrayAsync(ct);
        return View(new OperationsSettings(warehouses, shortages, await OrderUnits.IsEnabledAsync(db, ct)){Orders=sources});
    }

    [HttpPost]
    public async Task<IActionResult> Warehouse(int warehouseId, byte mode, bool recountEnabled, CancellationToken ct)
    {
        if (!ModelState.IsValid || warehouseId <= 0 || mode > 2) return BadRequest();
        int userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                EXEC dbo.SetSalesReservationMode @Mode={mode}, @WarehouseId={warehouseId},
                    @RecountEnabled={recountEnabled}, @UserId={userId}
                """, ct);
            TempData["Success"] = "Đã lưu cài đặt kho.";
        }
        catch (SqlException exception) when (exception.Number is 51120 or 51125)
        {
            TempData["Error"] = exception.Message;
        }
        return RedirectToAction(nameof(Index));
    }
}

