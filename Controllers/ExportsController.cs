using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.SalesRead)]
public sealed partial class ExportsController(WarehouseDbContext db, StockPostingService posting) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Pending(int? warehouseId, int page, CancellationToken ct)
    {
        if (!Access.Can(User,Access.Export) && !Access.Can(User,Access.PostExport)) return Forbid();
        if (warehouseId.HasValue && !Access.CanAccess(User,warehouseId.Value)) return Forbid();
        var receipts = db.ExportReceipts.Where(e => e.Status == "APPROVED");
        if (!User.IsInRole(Access.Admin))
        {
            var assigned = Access.AssignedWarehouses(User);
            receipts = receipts.Where(e => assigned.Contains(e.WarehouseId));
        }
        if (warehouseId.HasValue) receipts = receipts.Where(e => e.WarehouseId == warehouseId);
        var rows = from e in receipts
                   join w in db.Warehouses on e.WarehouseId equals w.WarehouseId
                   orderby e.ExportDate, e.ExportId
                   select new PendingDocument("Exports",e.ExportId,e.ExportCode,w.WarehouseCode,e.Status);
        return View(await ListQuery.PageAsync(rows,new ListFilter { WarehouseId=warehouseId, Page=page },ct));
    }

    [HttpGet, Authorize(Policy = Access.Export)]
    public async Task<IActionResult> Create(int orderId, CancellationToken ct)
    {
        var order = await db.SalesOrders.AsNoTracking().SingleOrDefaultAsync(row => row.SalesOrderId == orderId, ct);
        if (order is null) return NotFound();
        if (!Access.CanAccess(User, order.WarehouseId)) return Forbid();
        if (order.Status is not ("APPROVED" or "PREPARING")) return Conflict();
        var form = await PopulateAsync(new CreateExportForm(), order, ct);
        form.Lines = form.OrderLines.Select(line => new ExportLineInput { SalesOrderDetailId = line.Id }).ToList();
        return View(form);
    }

    [HttpPost, Authorize(Policy = Access.Export)]
    public async Task<IActionResult> Create(int orderId, CreateExportForm form, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var order = await db.SalesOrders.FromSqlInterpolated($"SELECT * FROM dbo.SalesOrders WITH (UPDLOCK,HOLDLOCK) WHERE SalesOrderId={orderId}").AsNoTracking().SingleOrDefaultAsync(ct);
        if (order is null) return NotFound();
        if (!Access.CanAccess(User, order.WarehouseId) || !TryEmployee(out int employeeId)) return Forbid();
        if (order.Status is not ("APPROVED" or "PREPARING")) return Conflict();
        await PopulateAsync(form, order, ct);
        var requested = ValidateLines(form);
        var sourceLines = form.OrderLines.ToDictionary(line => line.Id);
        if (!ModelState.IsValid)
        {
            Normalize(form);
            return View(form);
        }

        var receipt = new ExportReceipt
        {
            ExportCode = form.Code.Trim(), SalesOrderId = orderId, WarehouseId = order.WarehouseId,
            CustomerId = order.CustomerId, CreatedBy = employeeId, ExportDate = DateTime.UtcNow
        };
        try
        {
            db.ExportReceipts.Add(receipt);
            await db.SaveChangesAsync(ct);
            db.ExportDetails.AddRange(requested.Select(line => new ExportDetail
            {
                ExportId = receipt.ExportId, SalesOrderId = orderId, SalesOrderDetailId = line.SalesOrderDetailId,
                WarehouseId = order.WarehouseId, LocationId = line.LocationId,
                ProductId = sourceLines[line.SalesOrderDetailId].ProductId, Quantity = OrderUnits.BaseQuantity(line.Quantity, sourceLines[line.SalesOrderDetailId].UnitFactor)
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Mã phiếu đã tồn tại hoặc dữ liệu nguồn đã thay đổi.");
            Normalize(form);
            return View(form);
        }
        return RedirectToAction(nameof(Details), new { id = receipt.ExportId });
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var receipt = await db.ExportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ExportId == id, ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId)) return Forbid();
        return View(await ReadAsync(receipt, Guid.NewGuid(), ct));
    }

    [HttpPost, Authorize(Policy = Access.PostExport)]
    public async Task<IActionResult> Post(int id, Guid requestId, string? version, CancellationToken ct)
    {
        var receipt = await db.ExportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ExportId == id, ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId) || !TryEmployee(out int employeeId)) return Forbid();
        if (requestId == Guid.Empty) return BadRequest();
        // The posting procedure opens its own transaction. Keep the draft lock on this
        // connection from the version check until posting finishes.
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await LockDraftAsync(id, "Session", ct))
                return Conflict("Phiếu xuất đang được cập nhật. Hãy mở lại phiếu.");
            receipt = await db.ExportReceipts.AsNoTracking().SingleAsync(row => row.ExportId == id, ct);
            if (receipt.Status == "APPROVED" &&
                PostingVersion(receipt, await GetLinesAsync(db, id, ct)) != version)
            {
                TempData["Error"] = "Phiếu xuất đã thay đổi hoặc chưa được đối chiếu. Hãy kiểm tra lại trước khi chốt.";
                return RedirectToAction(nameof(Details), new { id });
            }
            await posting.PostAsync("EXPORT", id, employeeId, requestId, ct);
        }
        catch (SqlException error) when (StockPostingService.IsUserConflict(error.Number))
        {
            ModelState.AddModelError("", StockPostingService.MessageFor(error));
            return View(nameof(Details), await ReadAsync(receipt, requestId, ct));
        }
        finally
        {
            try
            {
                if (db.Database.GetDbConnection().State == System.Data.ConnectionState.Open)
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        IF APPLOCK_MODE(N'public', {DraftLockResource(id)}, N'Session') = N'Exclusive'
                            EXEC sys.sp_releaseapplock @Resource={DraftLockResource(id)}, @LockOwner=N'Session';
                        """, CancellationToken.None);
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }
        TempData["Success"] = "Phiếu xuất đã được ghi sổ.";
        return RedirectToAction(nameof(Details), new { id });
    }

    internal static Task<List<ExportLineSummary>> GetLinesAsync(WarehouseDbContext db, int id, CancellationToken ct, int except = 0) =>
        (from line in db.ExportDetails
         join product in db.Products on line.ProductId equals product.ProductId
         join location in db.WarehouseLocations on line.LocationId equals location.LocationId
         join unit in db.Units on product.UnitId equals unit.UnitId
         where line.ExportId == id
         orderby line.ExportDetailId
         select new ExportLineSummary(line.ExportDetailId, product.ProductCode + " · " + product.ProductName, location.LocationCode, line.Quantity,
             db.DeliveryDetails.Where(d => d.ExportDetailId == line.ExportDetailId && d.DeliveryId != except).Sum(d => d.Quantity),
             (from d in db.DeliveryDetails join t in db.Deliveries on d.DeliveryId equals t.DeliveryId
              where d.ExportDetailId == line.ExportDetailId && t.DeliveryStatus == "DELIVERED" select d.Quantity).Sum(),
             unit.UnitName)).ToListAsync(ct);

    private async Task<CreateExportForm> PopulateAsync(CreateExportForm input, SalesOrder order, CancellationToken ct)
    {
        input.OrderId = order.SalesOrderId;
        input.OrderCode = order.OrderCode;
        input.OrderLines = await SalesController.GetLinesAsync(db, order.SalesOrderId, ct);
        int[] productIds = input.OrderLines.Select(line => line.ProductId).Distinct().ToArray();
        input.Stock = await (from stock in db.Stock
                             join location in db.WarehouseLocations on stock.LocationId equals location.LocationId
                             where stock.WarehouseId == order.WarehouseId && productIds.Contains(stock.ProductId)
                                 && stock.Quantity > 0 && location.IsActive && !location.IsQuarantine
                             orderby location.LocationCode
                             select new StockChoice(stock.ProductId, stock.LocationId, location.LocationCode, stock.Quantity)).ToListAsync(ct);
        return input;
    }

    private void Normalize(CreateExportForm input)
    {
        var attempted = input.Lines.ToLookup(line => line.SalesOrderDetailId);
        var sources = input.OrderLines.DistinctBy(line => line.Id).ToList();
        var display = sources.SelectMany(source => attempted[source.Id].DefaultIfEmpty(new ExportLineInput { SalesOrderDetailId = source.Id })
            .Select(line => (Source: source, Input: line))).ToList();
        bool sameOrder = input.Lines.Select(line => line.SalesOrderDetailId).SequenceEqual(display.Select(row => row.Source.Id));
        input.OrderLines = display.Select(row => row.Source).ToList();
        input.Lines = display.Select(row => row.Input).ToList();
        if (!sameOrder)
            foreach (string key in ModelState.Keys.Where(key => key.StartsWith("Lines[", StringComparison.Ordinal)).ToArray())
                ModelState.Remove(key);
    }
    private bool TryEmployee(out int employeeId) => int.TryParse(User.FindFirst(Access.EmployeeClaim)?.Value, out employeeId);

    private async Task<ExportDetails> ReadAsync(ExportReceipt receipt, Guid requestId, CancellationToken ct)
    {
        var warehouse = await db.Warehouses.Where(row => row.WarehouseId == receipt.WarehouseId).Select(row => row.WarehouseName).SingleAsync(ct);
        var lines = await GetLinesAsync(db, receipt.ExportId, ct);
        var deliveries = await db.Deliveries.AsNoTracking().Where(row => row.ExportId == receipt.ExportId).OrderByDescending(row => row.DeliveryId).ToListAsync(ct);
        long? postingId = await db.StockPostings.Where(row => row.ExportId == receipt.ExportId).Select(row => (long?)row.PostingId).SingleOrDefaultAsync(ct);
        var events = await db.Database.SqlQuery<DeliveryEvent>($"""
            SELECT d.DeliveryId,u.UserName AS Actor,l.ActionName,l.Details,l.CreatedAt FROM dbo.ActivityLogs l
            JOIN dbo.Users u ON u.UserId=l.UserId JOIN dbo.Deliveries d ON l.RecordId=CONVERT(varchar(50),d.DeliveryId)
            WHERE d.ExportId={receipt.ExportId} AND l.TableName='Deliveries' AND l.ActionName IN ('FAILED','DELIVERED','PARTIAL_DROP','CANCELLED','WAITING','SHIPPING','DRAFT','EDIT_TRIP')
            UNION ALL
            SELECT d.DeliveryId,u.UserName,n.Step,n.Note,n.WrittenAt
            FROM dbo.DispatchNotes n JOIN dbo.Users u ON u.UserId=n.ActorId JOIN dbo.Deliveries d ON d.DeliveryId=n.DocumentId
            WHERE d.ExportId={receipt.ExportId} AND n.Kind='delivery' AND n.Step IN ('RETRY','BACK')
            ORDER BY CreatedAt DESC
            """).ToArrayAsync(ct);
        var pieces=await (from d in db.DeliveryDetails join l in db.ExportDetails on d.ExportDetailId equals l.ExportDetailId
            join p in db.Products on l.ProductId equals p.ProductId join u in db.Units on p.UnitId equals u.UnitId
            where d.ExportId==receipt.ExportId orderby d.DeliveryDetailId
            select new DeliveryItem(d.DeliveryId,d.DeliveryDetailId,p.ProductCode+" · "+p.ProductName,u.UnitName,d.Quantity)).ToArrayAsync(ct);
        if(await DeliveryRecovery.Ready(db,ct))
        {
            ViewData["Back"]=await DeliveryRecovery.Returns(db,receipt.ExportId).ToArrayAsync(ct);
            ViewData["Isolation"]=await db.WarehouseLocations.AsNoTracking().Where(b=>b.WarehouseId==receipt.WarehouseId&&b.IsActive&&b.IsQuarantine).ToArrayAsync(ct);
            ViewData["Replacement"]=await db.Database.SqlQuery<int>($"""
                SELECT l.SalesReturnId AS Value FROM dbo.ExchangeOrders e JOIN dbo.ReturnDetails l ON l.ReturnDetailId=e.ReturnDetailId WHERE e.ExportId={receipt.ExportId}
                """).SingleOrDefaultAsync(ct);
        }
        if(Access.Can(User,Access.Deliver)&&deliveries.Any(d=>d.DeliveryStatus is "WAITING" or "SHIPPING" or "FAILED")&&await DriversController.Ready(db,ct))
        {
            ViewData["Drivers"]=await db.Database.SqlQueryRaw<NamedDriver>("SELECT UserId,UserName FROM dbo.TripDrivers ORDER BY UserName").ToArrayAsync(ct);
            ViewData["Assigned"]=await db.Database.SqlQuery<DispatchAssignment>($"""
                SELECT a.AssignmentId,a.DeliveryId,u.UserName,a.Parcels,a.ExpiresAt FROM dbo.DriverTrips a
                JOIN dbo.Deliveries d ON d.DeliveryId=a.DeliveryId JOIN dbo.Users u ON u.UserId=a.DriverId
                WHERE d.ExportId={receipt.ExportId} AND a.EndedAt IS NULL AND a.ExpiresAt>SYSUTCDATETIME()
                """).ToArrayAsync(ct);
        }
        return new ExportDetails(receipt, warehouse, lines, deliveries, postingId, requestId, events)
            { Items = pieces, PostingVersion = PostingVersion(receipt, lines) };
    }

    private static string PostingVersion(ExportReceipt receipt, IReadOnlyList<ExportLineSummary> lines) =>
        DraftVersion.For(receipt.ExportId, receipt.ExportCode, receipt.Status,
            lines.Select(line => new { line.Id, line.Product, line.Location, line.Quantity, line.Unit }).ToArray());

    private List<ExportLineInput> ValidateLines(CreateExportForm form)
    {
        var requested = form.Lines.Where(line => line.Quantity != 0 || line.LocationId != 0).ToList();
        var sourceLines = form.OrderLines.ToDictionary(line => line.Id);
        if (requested.Count is < 1 or > 50 ||
            
            requested.Any(line => !sourceLines.TryGetValue(line.SalesOrderDetailId, out var source)
                || !OrderUnits.TryConvert(line.Quantity, source.UnitFactor, out var amount) || amount > source.Remaining
                || !form.Stock.Any(stock => stock.ProductId == source.ProductId && stock.LocationId == line.LocationId && stock.Quantity >= amount)))
            ModelState.AddModelError("", "Chọn các dòng trong đơn, số lượng dương trong phần còn lại và một ô có đủ tồn bán được.");
        if (requested.All(line => DocumentRules.IsAmount(line.Quantity)) &&
            requested.GroupBy(line => line.SalesOrderDetailId).Any(group => sourceLines.TryGetValue(group.Key, out var original) &&
                group.Sum(line => line.Quantity) > OrderUnits.DisplayQuantity(original.Remaining, original.UnitFactor)))
            ModelState.AddModelError("", "Tổng lượng xuất phân bổ cho cùng dòng đơn vượt phần còn lại.");
        return requested;
    }
}



