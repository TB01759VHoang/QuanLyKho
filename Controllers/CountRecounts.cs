using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class CountsController
{
    [HttpPost, Authorize(Policy = Access.Count)]
    public async Task<IActionResult> Recount(int id, int lineId, decimal? quantity, CancellationToken ct)
    {
        if (!TryCounter(out int employeeId)) return Forbid();
        if (!ModelState.IsValid || quantity is null || !DocumentRules.IsAmount(quantity.Value))
            return CountError(id, "Nhập số đếm thứ hai hợp lệ.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock", ct);
        var count = await db.StockChecks.FromSqlInterpolated(
            $"SELECT * FROM dbo.StockChecks WITH (UPDLOCK,HOLDLOCK) WHERE StockCheckId={id}").SingleOrDefaultAsync(ct);
        if (count is null) return NotFound();
        if (!Access.CanAccess(User, count.WarehouseId)) return Forbid();
        if (!count.EnforceRecount || count.Status != "COUNTING") return Conflict();
        if (shortage is not null && await shortage.EditErrorAsync(id,ct) is string editError)
            return CountError(id,editError);

        var lines = await db.StockCheckDetails.AsNoTracking().Where(row => row.StockCheckId == id).ToListAsync(ct);
        var line = lines.SingleOrDefault(row => row.StockCheckDetailId == lineId);
        if (line is null) return NotFound();
        if (lines.Any(row => !row.ActualQuantity.HasValue))
            return CountError(id, "Hoàn tất tất cả số đếm lần đầu trước khi đếm lại.");
        if (!await SnapshotMatchesAsync(count.WarehouseId, lines, ct))
            return CountError(id, "Tồn đã thay đổi từ lúc chụp. Hãy lập phiên kiểm kê mới.");
        if (line.CountedByEmployeeId == employeeId) return Forbid();

        var recounts = await ReadRecountsAsync(count, ct);
        var (required, _) = await ReadRecountPolicyAsync(count, lines, recounts, ct);
        if (!required.Contains(lineId) || recounts.ContainsKey(lineId)) return Conflict();
        db.Set<StockCheckRecount>().Add(new StockCheckRecount
        {
            StockCheckDetailId = lineId, FirstQuantity = line.ActualQuantity!.Value,
            Quantity = quantity.Value, EmployeeId = employeeId, RecordedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
        if (shortage is not null) await shortage.SyncAsync(count,employeeId,ct);
        await transaction.CommitAsync(ct);
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Policy = Access.ApproveCount), Authorize(Policy = Access.SalesRead)]
    public async Task<IActionResult> SaveShortageTask(int id, int orderId, string? resolution, CancellationToken ct)
    {
        if (!TryCounter(out int employee)) return Forbid();
        if (resolution?.Length > 250) return CountError(id, "Kết quả xử lý tối đa 250 ký tự.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock", ct);
        var count = await db.StockChecks.AsNoTracking().SingleOrDefaultAsync(row => row.StockCheckId == id, ct);
        if (count is null) return NotFound();
        if (!Access.CanAccess(User, count.WarehouseId)) return Forbid();

        int? owner = await db.Database.SqlQuery<int?>($"""
            SELECT AssignedEmployeeId AS [Value] FROM dbo.CountShortageTasks
            WHERE StockCheckId={id} AND SalesOrderId={orderId}
            """).SingleOrDefaultAsync(ct);
        if (owner is null)
        {
            if (!await db.Database.SqlQuery<int>($"""
                SELECT SalesOrderId AS [Value] FROM dbo.CountRelatedOrders
                WHERE StockCheckId={id} AND SalesOrderId={orderId}
                """).AnyAsync(ct)) return Conflict();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.CountShortageTasks(StockCheckId,SalesOrderId,WarehouseId,AssignedEmployeeId)
                VALUES({id},{orderId},{count.WarehouseId},{employee})
                """, ct);
        }
        else if (owner != employee && !User.IsInRole(Access.Admin)) return Forbid();

        if (!string.IsNullOrWhiteSpace(resolution))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.CountShortageTasks SET Resolution={resolution.Trim()}, ResolvedAt=SYSUTCDATETIME()
                WHERE StockCheckId={id} AND SalesOrderId={orderId}
                """, ct);
        await transaction.CommitAsync(ct);
        TempData["Success"] = "Đã lưu xử lý chênh lệch.";
        return RedirectToAction(nameof(Details), new { id });
    }

    private bool TryCounter(out int employeeId) => int.TryParse(User.FindFirst(Access.EmployeeClaim)?.Value, out employeeId);

    private IActionResult CountError(int id, string message)
    {
        TempData["Error"] = message;
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task<bool> SnapshotMatchesAsync(int warehouseId, IReadOnlyList<StockCheckDetail> lines, CancellationToken ct)
    {
        var current = await db.Stock.AsNoTracking().Where(row => row.WarehouseId == warehouseId)
            .ToDictionaryAsync(row => (row.LocationId, row.ProductId), ct);
        if (lines.All(line => line.SnapshotStockVersion.HasValue) && current.Count != lines.Count)
            return false;
        return lines.All(line => current.TryGetValue((line.LocationId, line.ProductId), out var stock)
            && stock.Quantity == line.SystemQuantity
            && (!line.SnapshotStockVersion.HasValue || stock.UpdatedAt == line.SnapshotStockVersion));
    }

    private IQueryable<StockCheckRecount> RecountsFor(int id) =>
        from recount in db.Set<StockCheckRecount>().AsNoTracking()
        join line in db.StockCheckDetails on recount.StockCheckDetailId equals line.StockCheckDetailId
        where line.StockCheckId == id
        select recount;

    private Task<Dictionary<int, StockCheckRecount>> ReadRecountsAsync(StockCheck count, CancellationToken ct) =>
        count.EnforceRecount
            ? RecountsFor(count.StockCheckId).ToDictionaryAsync(row => row.StockCheckDetailId, ct)
            : Task.FromResult(new Dictionary<int, StockCheckRecount>());

    private async Task<(HashSet<int> Required, List<CountStockGap> Gaps)> ReadRecountPolicyAsync(
        StockCheck count, IReadOnlyList<StockCheckDetail> lines, IReadOnlyDictionary<int, StockCheckRecount> recounts, CancellationToken ct)
    {
        var gaps = await db.Database.SqlQuery<CountStockGap>($"""
            SELECT g.ProductId, p.ProductCode, g.AfterFirstCount, g.AfterRecount
            FROM dbo.WarehouseCountShortages g JOIN dbo.Products p ON p.ProductId=g.ProductId
            WHERE g.StockCheckId={count.StockCheckId}
            """).ToListAsync(ct);

        var affectedProducts = gaps.Where(gap => gap.AfterFirstCount < 0).Select(gap => gap.ProductId).ToHashSet();
        var required = CountRecountRules.Required(lines,recounts.Keys,affectedProducts);
        return (required, gaps);
    }

    private async Task<CountReviewSummary?> ReadReviewSummaryAsync(StockCheck count, IReadOnlyList<StockCheckDetail> lines,
        IReadOnlyList<CountedLine> display, IReadOnlyDictionary<int, StockCheckRecount> recounts, CancellationToken ct)
    {
        if (!count.EnforceRecount) return null;
        var (required, gaps) = await ReadRecountPolicyAsync(count, lines, recounts, ct);
        int[] actorIds = lines.Select(line => line.CountedByEmployeeId ?? 0)
            .Concat(recounts.Values.Select(row => row.EmployeeId)).Append(count.ApprovedByEmployeeId ?? 0).Distinct().ToArray();
        var actors = await db.Employees.Where(row => actorIds.Contains(row.EmployeeId))
            .ToDictionaryAsync(row => row.EmployeeId, row => row.FullName, ct);
        var byId = display.ToDictionary(row => row.Id);
        bool ready = lines.All(line => line.ActualQuantity.HasValue) && count.Status == "COUNTING"
            && Access.Can(User, Access.Count) && TryCounter(out _);
        TryCounter(out int currentEmployee);
        var review = lines.Where(row => row.ActualQuantity.HasValue).Select(row =>
        {
            var recount = recounts.GetValueOrDefault(row.StockCheckDetailId);
            var item = byId[row.StockCheckDetailId];
            return new CountReviewLine(item.Id, item.Product, item.Location, recount?.FirstQuantity ?? row.ActualQuantity!.Value,
                actors.GetValueOrDefault(row.CountedByEmployeeId ?? 0), row.CountedAt, recount?.Quantity,
                recount is null ? null : actors.GetValueOrDefault(recount.EmployeeId), recount?.RecordedAt,
                required.Contains(item.Id), ready && required.Contains(item.Id) && recount is null && currentEmployee != row.CountedByEmployeeId);
        }).ToList();
        var orders = new List<CountRelatedOrder>();
        if (Access.Can(User,Access.ApproveCount) && Access.Can(User,Access.SalesRead))
            orders = await db.Database.SqlQuery<CountRelatedOrder>($"""
                SELECT o.SalesOrderId,o.OrderCode AS Code,COALESCE(p.Held,CONVERT(decimal(28,2),0)) AS Held,
                    e.FullName AS Owner,t.AssignedEmployeeId,t.Resolution
                FROM dbo.SalesOrders o
                LEFT JOIN dbo.CountRelatedOrders p ON p.SalesOrderId=o.SalesOrderId AND p.StockCheckId={count.StockCheckId}
                LEFT JOIN dbo.CountShortageTasks t ON t.SalesOrderId=o.SalesOrderId AND t.StockCheckId={count.StockCheckId}
                LEFT JOIN dbo.Employees e ON e.EmployeeId=t.AssignedEmployeeId
                WHERE o.WarehouseId={count.WarehouseId} AND (p.SalesOrderId IS NOT NULL OR t.SalesOrderId IS NOT NULL)
                """).OrderBy(row => row.SalesOrderId).ToListAsync(ct);
        return new CountReviewSummary(review, gaps.Where(gap => gap.AfterRecount < 0).ToList(),
            actors.GetValueOrDefault(count.ApprovedByEmployeeId ?? 0), orders);
    }
}

