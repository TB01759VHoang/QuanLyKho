using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed record PeriodBalance(int WarehouseId, string Warehouse, string Code, string Product, string Unit,
    decimal Closing, decimal Inbound, decimal Sales, decimal Internal, decimal IncomingTransfer, decimal OutgoingTransfer,
    decimal CustomerReturn, decimal SupplierReturn, decimal Adjustment, decimal Net)
{
    public decimal Opening => Closing - Net;
}

public sealed partial class InventoryController
{
    [HttpGet]
    public async Task<IActionResult> Balance(ListFilter filter, CancellationToken ct)
    {
        if(filter.WarehouseId is int warehouse && !Access.CanAccess(User,warehouse))return Forbid();
        filter.To ??= WarehouseTime.Today;
        filter.From ??= filter.To;
        if(!ModelState.IsValid || filter.From>filter.To) return BadRequest("Khoảng ngày không hợp lệ.");
        await ListQuery.PrepareAsync(db,User,filter,[],ct);
        var start=WarehouseTime.StartUtc(filter.From.Value);
        var end=WarehouseTime.EndUtc(filter.To.Value);
        // Closing = current less movements after the period. Keep quarantined and normal physical stock.
        var query=db.Database.SqlQuery<PeriodBalance>($"""
            SELECT w.WarehouseId,w.WarehouseCode AS Warehouse,p.ProductCode AS Code,p.ProductName AS Product,u.UnitName AS Unit,
                SUM(m.Balance) AS Closing,SUM(m.Delta) AS Net,
                SUM(CASE WHEN m.Kind IN ('IMPORT','IMPORT_QUARANTINE') THEN m.Delta ELSE 0 END) AS Inbound,
                SUM(CASE WHEN m.Kind='EXPORT' THEN -m.Delta ELSE 0 END) AS Sales,
                SUM(CASE WHEN m.Kind='DEPARTMENT_ISSUE' THEN -m.Delta ELSE 0 END) AS Internal,
                SUM(CASE WHEN m.Kind='TRANSFER_IN' THEN m.Delta ELSE 0 END) AS IncomingTransfer,
                SUM(CASE WHEN m.Kind='TRANSFER_OUT' THEN -m.Delta ELSE 0 END) AS OutgoingTransfer,
                SUM(CASE WHEN m.Kind='SALES_RETURN' THEN m.Delta ELSE 0 END) AS CustomerReturn,
                SUM(CASE WHEN m.Kind='PURCHASE_RETURN' THEN -m.Delta ELSE 0 END) AS SupplierReturn,
                SUM(CASE WHEN m.Kind='ADJUST' THEN m.Delta ELSE 0 END) AS Adjustment
            FROM (
                SELECT WarehouseId,ProductId,Quantity Balance,CAST(0 AS decimal(18,2)) Delta,'' Kind FROM dbo.Stock
                UNION ALL
                SELECT WarehouseId,ProductId,CASE WHEN ChangedAt>={end} THEN -QuantityChange ELSE 0 END,
                    CASE WHEN ChangedAt<{end} THEN QuantityChange ELSE 0 END,ChangeType
                FROM dbo.StockHistory WHERE ChangedAt>={start}
            ) m
            JOIN dbo.Products p ON p.ProductId=m.ProductId JOIN dbo.Units u ON u.UnitId=p.UnitId
            JOIN dbo.Warehouses w ON w.WarehouseId=m.WarehouseId
            GROUP BY w.WarehouseId,w.WarehouseCode,p.ProductCode,p.ProductName,u.UnitName
            """);
        int[] assigned=Access.AssignedWarehouses(User);
        if(!User.IsInRole(Access.Admin)) query=query.Where(r=>assigned.Contains(r.WarehouseId));
        if(filter.WarehouseId.HasValue)query=query.Where(r=>r.WarehouseId==filter.WarehouseId);
        if(!string.IsNullOrEmpty(filter.Search))query=query.Where(r=>r.Code.Contains(filter.Search)||r.Product.Contains(filter.Search));
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var result=await ListQuery.PageAsync(query.OrderBy(r=>r.Warehouse).ThenBy(r=>r.Code),filter,ct);
        await tx.CommitAsync(ct);
        return View(result);
    }
}
