using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.WarehouseRead)]
public sealed partial class InventoryController(WarehouseDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(int? warehouseId, string? search, int page = 1, CancellationToken ct = default, int? productId = null)
    {
        if (warehouseId.HasValue && !Access.CanAccess(User, warehouseId.Value)) return Forbid();
        search = search?.Trim();
        if (search?.Length > 150) search = search[..150];
        int[] assigned = Access.AssignedWarehouses(User);
        var stock = db.Stock.AsNoTracking();
        if (!User.IsInRole(Access.Admin)) stock = stock.Where(row => assigned.Contains(row.WarehouseId));
        if (warehouseId.HasValue) stock = stock.Where(row => row.WarehouseId == warehouseId.Value);

        StockFocus? focus = null;
        if (productId.HasValue)
        {
            if (!warehouseId.HasValue) return BadRequest();
            focus = await db.Database.SqlQuery<StockFocus>($"""
                SELECT w.WarehouseCode AS Warehouse, p.ProductCode + N' · ' + p.ProductName AS Product, u.UnitName AS Unit,
                    ISNULL(a.Eligible,0) AS Eligible, ISNULL(a.Held,0) AS Held, ISNULL(a.Available,0) AS Available
                FROM dbo.Products p JOIN dbo.Units u ON u.UnitId=p.UnitId
                CROSS JOIN dbo.Warehouses w
                LEFT JOIN dbo.SalesAvailability a ON a.ProductId=p.ProductId AND a.WarehouseId=w.WarehouseId
                WHERE p.ProductId={productId.Value} AND w.WarehouseId={warehouseId.Value}
                """).SingleOrDefaultAsync(ct);
            if (focus is null) return NotFound();
            if(await StockBand.Installed(db,ct))
                ViewData["Limits"]=await StockBand.Query(db).SingleOrDefaultAsync(x=>x.WarehouseId==warehouseId.Value&&x.ProductId==productId.Value,ct);
            stock = stock.Where(row => row.ProductId == productId.Value);
        }

        var data = from row in stock
                   join warehouse in db.Warehouses on row.WarehouseId equals warehouse.WarehouseId
                   join location in db.WarehouseLocations on row.LocationId equals location.LocationId
                   join product in db.Products on row.ProductId equals product.ProductId
                   join unit in db.Units on product.UnitId equals unit.UnitId
                   where productId != null || search == null || search == "" || product.ProductCode.Contains(search) || product.ProductName.Contains(search)
                   orderby warehouse.WarehouseCode, location.LocationCode, product.ProductCode
                   select new StockRow(row.WarehouseId,row.ProductId,warehouse.WarehouseCode, location.LocationCode, product.ProductCode, product.ProductName,
                       unit.UnitName, row.Quantity, location.IsQuarantine);

        int pages = Math.Max(1, (int)Math.Ceiling(await data.CountAsync(ct) / 25d));
        page = Math.Clamp(page, 1, pages);
        return View(new StockList(warehouseId, search, page, pages, await data.Skip((page - 1) * 25).Take(25).ToListAsync(ct), await ChoicesAsync(ct), productId, focus));
    }

    [HttpGet]
    public async Task<IActionResult> History(int? warehouseId, string? search, DateOnly? from, DateOnly? to, int page = 1, CancellationToken ct = default,string? movement=null)
    {
        if (warehouseId.HasValue && !Access.CanAccess(User, warehouseId.Value)) return Forbid();
        search = search?.Trim();
        if (search?.Length > 150) search = search[..150];
        int[] assigned = Access.AssignedWarehouses(User);
        var history = db.StockHistory.AsNoTracking();
        if (!User.IsInRole(Access.Admin)) history = history.Where(row => assigned.Contains(row.WarehouseId));
        if (warehouseId.HasValue) history = history.Where(row => row.WarehouseId == warehouseId.Value);
        if(!string.IsNullOrWhiteSpace(movement))
        {
            if(movement.Length>40)return BadRequest();
            history=movement=="IMPORT"
                ?history.Where(h=>h.ChangeType=="IMPORT"||h.ChangeType=="IMPORT_QUARANTINE")
                :history.Where(h=>h.ChangeType==movement);
        }
        if (from.HasValue) history = history.Where(row => row.ChangedAt >= WarehouseTime.StartUtc(from.Value));
        if (to.HasValue)
        {
            DateTime end = WarehouseTime.EndUtc(to.Value);
            history = history.Where(row => row.ChangedAt < end);
        }
        var data = from row in history
                   join posting in db.StockPostings on row.PostingId equals posting.PostingId
                   join warehouse in db.Warehouses on row.WarehouseId equals warehouse.WarehouseId
                   join location in db.WarehouseLocations on row.LocationId equals location.LocationId
                   join product in db.Products on row.ProductId equals product.ProductId
                   join employee in db.Employees on row.ChangedBy equals employee.EmployeeId
                   where search == null || search == "" || product.ProductCode.Contains(search) || product.ProductName.Contains(search)
                   orderby row.ChangedAt descending, row.PostingId descending, row.DetailId, row.ChangeType
                   select new HistoryRow(row.PostingId, row.ChangeType, row.WarehouseId, warehouse.WarehouseCode, location.LocationCode,
                       product.ProductCode + " · " + product.ProductName, row.QuantityChange, employee.FullName, row.ChangedAt, posting.ImportId, posting.ExportId,
                       posting.TransferId ?? db.Set<TransferReceipt>().Where(receipt => receipt.TransferReceiptId == posting.TransferReceiptId)
                           .Select(receipt => (int?)receipt.TransferId).FirstOrDefault(), posting.SalesReturnId, posting.PurchaseReturnId,
                       db.StockAdjustments.Where(adjustment => adjustment.AdjustmentId == posting.AdjustmentId).Select(adjustment => adjustment.StockCheckId).FirstOrDefault());

        int pages = Math.Max(1, (int)Math.Ceiling(await data.CountAsync(ct) / 25d));
        page = Math.Clamp(page, 1, pages);
        return View(new HistoryList(warehouseId, search, from, to, page, pages,
            await data.Skip((page - 1) * 25).Take(25).ToListAsync(ct), await ChoicesAsync(ct),movement));
    }

    [HttpGet]
    public async Task<IActionResult> LotExpiry(int? warehouseId, int days = 30, string? search = null, CancellationToken ct = default)
    {
        if (warehouseId.HasValue && !Access.CanAccess(User, warehouseId.Value)) return Forbid();
        if (!ModelState.IsValid || days is < 0 or > 3660 || warehouseId is <= 0) return BadRequest("Bộ lọc hạn dùng không hợp lệ.");
        search = search?.Trim();
        if (search?.Length > 150) search = search[..150];
        if (!IsLotCatalog())
            return View(new LotExpiryList(warehouseId, days, search, [], await ChoicesAsync(ct), "Báo cáo lô chưa được cấu hình cho môi trường này."));

        ViewData["RecallReady"]=await RecallReady(ct);
        var snapshots = await LotReportQueries.Expiring(db, User, warehouseId, days, search, DateTime.UtcNow).ToArrayAsync(ct);
        var items = snapshots.Select(row => new LotExpiryRow(row.WarehouseId, row.WarehouseCode, row.LocationCode,
            row.ProductCode, row.ProductName, row.LotId, row.LotCode, row.Quantity, row.ExpiryDate,
            row.ExpiryDate.DayNumber - row.WarehouseDate.DayNumber, row.IsQuarantine)
            { LocationId = row.LocationId, ProductId = row.ProductId, WarehouseDate = row.WarehouseDate }).ToArray();
        return View(new LotExpiryList(warehouseId, days, search, items, await ChoicesAsync(ct), null));
    }

    private sealed record LotPeriod(decimal Total,decimal FromStart,decimal Lowest);

    [HttpGet]
    public async Task<IActionResult> LotCard(int warehouseId, int locationId, int productId, int lotId,
        DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default)
    {
        if (!Access.CanAccess(User, warehouseId)) return Forbid();
        if (!ModelState.IsValid || warehouseId <= 0 || locationId <= 0 || productId <= 0 || lotId <= 0 || (from.HasValue && to.HasValue && to < from))
            return BadRequest("Phạm vi hoặc khoảng ngày thẻ kho không hợp lệ.");
        if (!IsLotCatalog()) return View(new LotCardList(warehouseId, locationId, productId, lotId, from, to, [],
            "Báo cáo lô chưa được cấu hình cho môi trường này."));
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        decimal current = await db.Database.SqlQuery<decimal>($"""
            SELECT COALESCE(SUM(Quantity),0) AS Value FROM dbo.StockLotBalances
            WHERE WarehouseId={warehouseId} AND LocationId={locationId} AND ProductId={productId} AND LotId={lotId}
            """).SingleAsync(ct);
        DateTime start=from.HasValue?WarehouseTime.StartUtc(from.Value):DateTime.MinValue;
        DateTime end=to.HasValue?WarehouseTime.EndUtc(to.Value):DateTime.MaxValue;
        // Keep the full history check in SQL. Transfer only events from the requested period.
        var summary=await db.Database.SqlQuery<LotPeriod>($"""
            SELECT COALESCE(SUM(QuantityChange),0) AS Total,
                   COALESCE(SUM(CASE WHEN ChangedAt>={start} THEN QuantityChange ELSE 0 END),0) AS FromStart,
                   COALESCE(MIN(Running),0) AS Lowest
            FROM (SELECT ChangedAt,QuantityChange,
                         SUM(QuantityChange) OVER (ORDER BY ChangedAt,PostingId ROWS UNBOUNDED PRECEDING) AS Running
                  FROM dbo.LotStockHistory
                  WHERE WarehouseId={warehouseId} AND LocationId={locationId} AND ProductId={productId} AND LotId={lotId}) ledger
            """).SingleAsync(ct);
        var events = await db.Database.SqlQuery<LotCardEvent>($"""
            SELECT h.PostingId,h.ChangeType,h.ChangedAt,h.QuantityChange,e.FullName AS Employee
            FROM dbo.LotStockHistory h JOIN dbo.Employees e ON e.EmployeeId=h.ChangedBy
            WHERE h.WarehouseId={warehouseId} AND h.LocationId={locationId} AND h.ProductId={productId} AND h.LotId={lotId}
              AND h.ChangedAt>={start} AND h.ChangedAt<{end}
            ORDER BY h.ChangedAt,h.PostingId
            """).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        decimal opening = current - summary.Total;
        if (opening < 0m || opening + summary.Lowest < 0m)
            return BadRequest("Lịch sử lô không khớp số dư. Cần đối soát trước khi xem thẻ kho.");
        try
        {
            decimal periodOpening = current - summary.FromStart;
            var rows = LotOperationsPlanner.BuildLotCard(events,periodOpening);
            decimal periodClosing = rows.Count == 0 ? periodOpening : rows[^1].RunningQuantity;
            return View(new LotCardList(warehouseId, locationId, productId, lotId, from, to, rows, null)
                { OpeningQuantity = periodOpening, ClosingQuantity = periodClosing });
        }
        catch (LotOperationsValidationException error) { return BadRequest(error.Message); }
    }

    [HttpGet]
    public async Task<IActionResult> Turnover(DateOnly? from = null, DateOnly? to = null, string? search = null, CancellationToken ct = default)
    {
        if (!ModelState.IsValid) return BadRequest("Bộ lọc vòng quay không hợp lệ.");
        from ??= WarehouseTime.Today.AddDays(-29);
        to ??= WarehouseTime.Today;
        if (to < from) return BadRequest("Khoảng ngày không hợp lệ.");
        search = search?.Trim();
        if (search?.Length > 150) search = search[..150];
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var snapshots = await LotReportQueries.Turnover(db, User, from.Value, to.Value, search).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        try
        {
            var items = LotOperationsPlanner.CalculateTurnover(snapshots, from.Value, to.Value);
            return View(new LotTurnoverList(from.Value, to.Value, search, items, null));
        }
        catch (LotOperationsValidationException error) { return BadRequest(error.Message); }
    }

    private async Task<List<SelectListItem>> ChoicesAsync(CancellationToken ct)
    {
        var warehouses = db.Warehouses.AsNoTracking();
        if (!User.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(User);
            warehouses = warehouses.Where(row => assigned.Contains(row.WarehouseId));
        }
        return await warehouses.OrderBy(row => row.WarehouseCode)
            .Select(row => new SelectListItem(row.WarehouseCode + " · " + row.WarehouseName, row.WarehouseId.ToString())).ToListAsync(ct);
    }

    private bool IsLotCatalog() => HasLotCatalog(db);
    internal static bool HasLotCatalog(WarehouseDbContext context) => System.Text.RegularExpressions.Regex.IsMatch(context.Database.GetDbConnection().Database,
        "\\AQuanLyKho_Integration_Lots_[A-Za-z0-9_]{1,100}\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}


