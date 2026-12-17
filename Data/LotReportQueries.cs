using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

/// <summary>Read-only report queries; warehouse scoping is applied before materialization.</summary>
public static class LotReportQueries
{
    public static IQueryable<LotExpiryReportSnapshot> Expiring(WarehouseDbContext db, ClaimsPrincipal user,
        int? warehouseId, int days, string? search, DateTime utcNow)
    {
        if (warehouseId.HasValue && !Access.CanAccess(user, warehouseId.Value)) throw new UnauthorizedAccessException();
        if (days is < 0 or > 3660) throw new ArgumentOutOfRangeException(nameof(days));
        var query = db.Database.SqlQuery<LotExpiryReportSnapshot>($"""
            SELECT b.WarehouseId,w.WarehouseCode,b.LocationId,loc.LocationCode,b.ProductId,p.ProductCode,p.ProductName,
                b.LotId,lot.LotCode,b.Quantity,lot.ExpiryDate,loc.IsQuarantine,
                CONVERT(date,{utcNow} AT TIME ZONE 'UTC' AT TIME ZONE
                    (CASE WHEN z.name IS NOT NULL THEN z.name ELSE N'UTC' END)) AS WarehouseDate
            FROM dbo.StockLotBalances b
            JOIN dbo.Warehouses w ON w.WarehouseId=b.WarehouseId
            JOIN dbo.WarehouseLocations loc ON loc.LocationId=b.LocationId AND loc.WarehouseId=b.WarehouseId
            JOIN dbo.Products p ON p.ProductId=b.ProductId
            JOIN dbo.InventoryLots lot ON lot.LotId=b.LotId AND lot.ProductId=b.ProductId
            JOIN dbo.WarehouseLotPolicies policy ON policy.WarehouseId=b.WarehouseId
            LEFT JOIN sys.time_zone_info z ON z.name=policy.WindowsTimeZoneId
            WHERE b.Quantity>0 AND w.IsActive=1 AND loc.IsActive=1 AND lot.ExpiryDate IS NOT NULL
                AND policy.PolicyApproved=1 AND NULLIF(LTRIM(RTRIM(policy.PolicyEvidence)),N'') IS NOT NULL
                AND z.name IS NOT NULL
            """);
        if (!user.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(user);
            query = query.Where(row => assigned.Contains(row.WarehouseId));
        }
        if (warehouseId.HasValue) query = query.Where(row => row.WarehouseId == warehouseId.Value);
        query = query.Where(row => row.ExpiryDate >= row.WarehouseDate && row.ExpiryDate <= row.WarehouseDate.AddDays(days));
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(row => row.ProductCode.Contains(search)
            || row.ProductName.Contains(search) || row.LotCode.Contains(search));
        return query.OrderBy(row => row.ExpiryDate).ThenBy(row => row.ProductCode).ThenBy(row => row.LotCode)
            .ThenBy(row => row.LocationCode).ThenBy(row => row.WarehouseId).ThenBy(row => row.LotId);
    }

    public static IQueryable<LotTurnoverSnapshot> Turnover(WarehouseDbContext db, ClaimsPrincipal user,
        DateOnly from, DateOnly to, string? search)
    {
        if (to < from) throw new ArgumentException("Khoảng ngày không hợp lệ.");
        DateTime start = WarehouseTime.StartUtc(from), end = WarehouseTime.EndUtc(to);
        var stock = db.Stock.AsNoTracking();
        var history = db.StockHistory.AsNoTracking();
        if (!user.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(user);
            stock = stock.Where(row => assigned.Contains(row.WarehouseId));
            history = history.Where(row => assigned.Contains(row.WarehouseId));
        }
        var products = db.Products.AsNoTracking().Where(p => stock.Any(s => s.ProductId == p.ProductId)
            || history.Any(h => h.ProductId == p.ProductId));
        if (!string.IsNullOrWhiteSpace(search)) products = products.Where(p => p.ProductCode.Contains(search) || p.ProductName.Contains(search));
        return products.Select(p => new LotTurnoverSnapshot(p.ProductId, p.ProductCode, p.ProductName,
            stock.Where(s => s.ProductId == p.ProductId).Sum(s => (decimal?)s.Quantity) ?? 0m,
            history.Where(h => h.ProductId == p.ProductId && h.ChangedAt >= start).Sum(h => (decimal?)h.QuantityChange) ?? 0m,
            history.Where(h => h.ProductId == p.ProductId && h.ChangedAt >= end).Sum(h => (decimal?)h.QuantityChange) ?? 0m,
            history.Where(h => h.ProductId == p.ProductId && h.ChangedAt >= start && h.ChangedAt < end
                && h.ChangeType == "EXPORT" && h.QuantityChange < 0).Sum(h => (decimal?)-h.QuantityChange) ?? 0m));
    }
}
