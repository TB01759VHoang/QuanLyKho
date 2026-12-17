using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed record RetryInfo(int DeliveryId,string DeliveryCode,string? Reason,int Latest,string? Note,DateTime? DueAt,int? Returned,long? Posted);
public sealed record RecoveredQuantity(int LineId,decimal Quantity);

[Authorize(Policy = Access.SalesRead)]
public sealed partial class SalesController(WarehouseDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(ListFilter filter, CancellationToken ct,bool? mine=null,bool customers=false,int? customerId=null)
    {
        if (filter.WarehouseId.HasValue && !Access.CanAccess(User, filter.WarehouseId.Value)) return Forbid();
        await ListQuery.PrepareAsync(db, User, filter, ["NEW", "APPROVED", "PREPARING", "COMPLETED", "CANCELLED", "TO_EXPORT", "TO_DELIVER"], ct);
        var orders = db.SalesOrders.AsNoTracking();
        bool personal=mine??(!User.IsInRole(Access.Admin)&&User.IsInRole(Access.SalesRepresentative));
        ViewData["SalesScope"]=personal;
        if(personal)
        {
            int owner=int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            orders=orders.Where(o=>o.CreatedByUserId==owner);
            ViewData["MySales"]=true;
        }
        if (!User.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(User);
            orders = orders.Where(row => assigned.Contains(row.WarehouseId));
        }
        if (filter.WarehouseId.HasValue) orders = orders.Where(row => row.WarehouseId == filter.WarehouseId);
        if(customers){
            var choices=await (from o in orders join c in db.Customers on o.CustomerId equals c.CustomerId
                select new {c.CustomerId,c.CustomerName}).Distinct().OrderBy(c=>c.CustomerName).ToListAsync(ct);
            ViewData["CustomerChoices"]=choices.Select(c=>new SelectListItem(c.CustomerName,c.CustomerId.ToString())).ToList();
            ViewData["ChosenCustomer"]=customerId;
            if(customerId.HasValue)orders=orders.Where(o=>o.CustomerId==customerId);
        }
        var progress = db.Set<SalesLineProgress>();
        var pendingLines = db.Database.SqlQueryRaw<int>("""
            SELECT p.SalesOrderDetailId AS Value FROM dbo.SalesLineProgress p
            OUTER APPLY (SELECT SUM(t.Quantity) Qty FROM dbo.FailedReturns r
                JOIN dbo.DeliveryDetails t ON t.DeliveryId=r.DeliveryId
                JOIN dbo.ExportDetails x ON x.ExportDetailId=t.ExportDetailId
                WHERE x.SalesOrderDetailId=p.SalesOrderDetailId) b
            WHERE p.Exported>p.Delivered+COALESCE(b.Qty,0)
            """);
        orders = filter.Status switch
        {
            "TO_EXPORT" => orders.Where(order => (order.Status == "APPROVED" || order.Status == "PREPARING")
                && progress.Any(line => line.SalesOrderId == order.SalesOrderId && line.Quantity > line.Exported + line.Cancelled)),
            "TO_DELIVER" => orders.Where(order => progress.Any(line => line.SalesOrderId == order.SalesOrderId && pendingLines.Contains(line.SalesOrderDetailId))),
            null or "" => orders,
            _ => orders.Where(row => row.Status == filter.Status)
        };
        if (!string.IsNullOrWhiteSpace(filter.Search)) orders = orders.Where(row => (row.OrderCode.Contains(filter.Search) || db.Customers.Any(customer => customer.CustomerId == row.CustomerId && customer.CustomerName.Contains(filter.Search))));
        if (filter.From.HasValue) orders = orders.Where(row => row.OrderDate >= WarehouseTime.StartUtc(filter.From.Value));
        if (filter.To.HasValue) orders = orders.Where(row => row.OrderDate < WarehouseTime.EndUtc(filter.To.Value));
        var rows = from order in orders
                   join customer in db.Customers on order.CustomerId equals customer.CustomerId
                   join warehouse in db.Warehouses on order.WarehouseId equals warehouse.WarehouseId
                   orderby order.SalesOrderId descending
                   select new SalesSummary(order.SalesOrderId, order.OrderCode, customer.CustomerName, warehouse.WarehouseName, order.OrderDate, order.Status);
        return View(await ListQuery.PageAsync(rows, filter, ct));
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var order = await db.SalesOrders.AsNoTracking().SingleOrDefaultAsync(row => row.SalesOrderId == id, ct);
        if (order is null) return NotFound();
        if (!Access.CanAccess(User, order.WarehouseId)) return Forbid();
        string customer = await db.Customers.Where(row => row.CustomerId == order.CustomerId).Select(row => row.CustomerName).SingleAsync(ct);
        string warehouse = await db.Warehouses.Where(row => row.WarehouseId == order.WarehouseId).Select(row => row.WarehouseName).SingleAsync(ct);
        var lines = await GetLinesAsync(db, id, ct);
        var receipts = await db.ExportReceipts.Where(row => row.SalesOrderId == id).OrderByDescending(row => row.ExportId)
            .Select(row => new ExportSummary(row.ExportId, row.ExportCode, row.ExportDate, row.Status)).ToListAsync(ct);
        var deliveries = await (from receipt in db.ExportReceipts
                                join delivery in db.Deliveries on receipt.ExportId equals delivery.ExportId
                                where receipt.SalesOrderId == id
                                orderby delivery.DeliveryId descending
                                select new SalesDeliverySummary(delivery.DeliveryCode, delivery.DeliveryStatus, receipt.ExportCode)).ToListAsync(ct);
        if(deliveries.Any(d=>d.Status=="FAILED")&&await DeliveryRecovery.Ready(db,ct)){
            ViewData["RetryInfo"]=await db.Database.SqlQuery<RetryInfo>($"""
                SELECT d.DeliveryId,d.DeliveryCode,f.Note AS Reason,ISNULL(n.NoteId,0) Latest,
                       CASE WHEN n.Step='RETRY' THEN n.Note END Note,n.DueAt,r.AdjustmentId Returned,p.PostingId Posted
                FROM dbo.ExportReceipts e JOIN dbo.Deliveries d ON d.ExportId=e.ExportId
                LEFT JOIN dbo.FailedReturns r ON r.DeliveryId=d.DeliveryId
                LEFT JOIN dbo.StockPostings p ON p.AdjustmentId=r.AdjustmentId
                OUTER APPLY(SELECT TOP(1) Note FROM dbo.DispatchNotes WHERE Kind='delivery'
                    AND DocumentId=d.DeliveryId AND Step='FAILED' ORDER BY NoteId DESC) f
                OUTER APPLY(SELECT TOP(1) NoteId,Note,Step,DueAt FROM dbo.DispatchNotes WHERE Kind='delivery'
                    AND DocumentId=d.DeliveryId ORDER BY NoteId DESC) n
                WHERE e.SalesOrderId={id} AND d.DeliveryStatus='FAILED' AND e.Status='COMPLETED'
                """).ToArrayAsync(ct);
            ViewData["Recovered"]=await db.Database.SqlQuery<RecoveredQuantity>($"""
                SELECT x.SalesOrderDetailId LineId,SUM(t.Quantity) Quantity
                FROM dbo.FailedReturns r JOIN dbo.DeliveryDetails t ON t.DeliveryId=r.DeliveryId
                JOIN dbo.ExportDetails x ON x.ExportDetailId=t.ExportDetailId
                JOIN dbo.ExportReceipts e ON e.ExportId=x.ExportId
                WHERE e.SalesOrderId={id} AND x.SalesOrderDetailId IS NOT NULL GROUP BY x.SalesOrderDetailId
                """).ToArrayAsync(ct);
        }
        var users = await db.Users.Where(user => user.UserId == order.CreatedByUserId || user.UserId == order.ApprovedByUserId)
            .ToDictionaryAsync(user => user.UserId, user => user.UserName, ct);
        var releaseReasons = await db.Database.SqlQuery<string>($"""
            SELECT TOP(1) r.ReleaseReason AS Value FROM dbo.SalesReservations r
            JOIN dbo.SalesOrderDetails d ON d.SalesOrderDetailId=r.SalesOrderDetailId
            WHERE d.SalesOrderId={id} AND r.ReleaseReason IS NOT NULL
            ORDER BY r.ReleasedAt DESC, r.SalesOrderDetailId DESC
            """).ToListAsync(ct);
        string version = DraftVersion.For(order, lines.Select(line => new SalesOrderDetail
        {
            SalesOrderDetailId = line.Id, SalesOrderId = id, ProductId = line.ProductId, Quantity = line.Quantity, UnitPrice = line.UnitPrice,
            TransactionUnitId = line.TransactionUnitId, UnitLabel = line.UnitLabel, UnitFactor = line.UnitFactor
        }).ToArray());
        if(await HasDecisions(ct))
        {
            var terms=await Policy(id,version,ct);
            version=terms.Version;
            ViewData["Actions"]=terms;
        }
        return View(new SalesDetails(order, customer, warehouse, lines, receipts, version,
            users.GetValueOrDefault(order.CreatedByUserId ?? 0), users.GetValueOrDefault(order.ApprovedByUserId ?? 0),
            deliveries, releaseReasons.SingleOrDefault(), await SalesStockModeAsync(order.WarehouseId, ct)));
    }

    [HttpGet, Authorize(Policy = Access.SalesWrite), Authorize(Policy = Access.SalesPrices)]
    public async Task<IActionResult> Create(CancellationToken ct) => View(await PopulateAsync(new SalesOrderForm { Lines = [new()] }, ct));

    [HttpPost, Authorize(Policy = Access.SalesWrite), Authorize(Policy = Access.SalesPrices)]
    public async Task<IActionResult> Create(SalesOrderForm input, CancellationToken ct)
    {
        if (input.WarehouseId > 0 && !Access.CanAccess(User, input.WarehouseId)) return Forbid();
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        await ValidateAsync(input, ct);
        await OrderUnits.ValidateAsync(db, input.Lines, true, ModelState, ct);

        if (!ModelState.IsValid)
        {
            await transaction.RollbackAsync(ct);
            return View(await PopulateAsync(input, ct));
        }

        var order = new SalesOrder { OrderCode = input.Code.Trim(), CustomerId = input.CustomerId, WarehouseId = input.WarehouseId, OrderDate = DateTime.UtcNow, CreatedByUserId = CurrentUserId };
        try
        {
            db.SalesOrders.Add(order);
            await db.SaveChangesAsync(ct);
            db.SalesOrderDetails.AddRange(input.Lines.Select(line => new SalesOrderDetail
            {
                SalesOrderId = order.SalesOrderId, ProductId = line.ProductId,
                Quantity = OrderUnits.BaseQuantity(line.Quantity,line.Unit?.Factor), UnitPrice = line.UnitPrice,
                TransactionUnitId = line.Unit?.UnitId, UnitLabel = line.Unit?.Label, UnitFactor = line.Unit?.Factor
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Mã đơn đã tồn tại hoặc danh mục đã thay đổi.");
            return View(await PopulateAsync(input, ct));
        }
        return RedirectToAction(nameof(Details), new { id = order.SalesOrderId });
    }

    private int CurrentUserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!, System.Globalization.CultureInfo.InvariantCulture);

    internal static Task<List<SalesLineSummary>> GetLinesAsync(WarehouseDbContext db, int id, CancellationToken ct) =>
        (from line in db.SalesOrderDetails
         join progress in db.Set<SalesLineProgress>() on line.SalesOrderDetailId equals progress.SalesOrderDetailId
         join product in db.Products on line.ProductId equals product.ProductId
         where line.SalesOrderId == id
         orderby line.SalesOrderDetailId
         select new SalesLineSummary(line.SalesOrderDetailId, line.ProductId, product.ProductCode + " · " + product.ProductName,
             line.Quantity, line.UnitPrice, progress.Exported, progress.Delivered, progress.Held, progress.Cancelled,
             line.TransactionUnitId, line.UnitLabel, line.UnitFactor)).ToListAsync(ct);

    private async Task<SalesOrderForm> PopulateAsync(SalesOrderForm input, CancellationToken ct)
    {
        var warehouses = db.Warehouses.Where(row => row.IsActive);
        if (!User.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(User);
            warehouses = warehouses.Where(row => assigned.Contains(row.WarehouseId));
        }
        input.Warehouses = await warehouses.OrderBy(row => row.WarehouseCode)
            .Select(row => new SelectListItem(row.WarehouseCode + " · " + row.WarehouseName, row.WarehouseId.ToString())).ToListAsync(ct);
        input.Customers = await db.Customers.Where(row => row.IsActive).OrderBy(row => row.CustomerCode)
            .Select(row => new SelectListItem(row.CustomerCode + " · " + row.CustomerName, row.CustomerId.ToString())).ToListAsync(ct);
        input.Products = await (from product in db.Products
                                join unit in db.Units on product.UnitId equals unit.UnitId
                                where product.IsActive
                                orderby product.ProductCode
                                select new SalesProductChoice(product.ProductId, product.ProductCode, product.ProductName, unit.UnitName, product.ListPrice))
            .ToListAsync(ct);
        input.UnitChoices = await OrderUnits.ChoicesAsync(db, true, ct);
        return input;
    }

    private async Task ValidateAsync(SalesOrderForm input, CancellationToken ct)
    {
        if (input.Lines.Count is < 1 or > 50 || input.Lines.Any(line => line.ProductId <= 0 || line.Quantity <= 0
            || !DocumentRules.IsAmount(line.Quantity) || !DocumentRules.IsAmount(line.UnitPrice)))
            ModelState.AddModelError(nameof(input.Lines), "Nhập từ 1 đến 50 dòng hàng. Số lượng dương, đơn giá không âm và tối đa hai chữ số thập phân.");
        if (!await db.Warehouses.AnyAsync(row => row.WarehouseId == input.WarehouseId && row.IsActive, ct))
            ModelState.AddModelError(nameof(input.WarehouseId), "Chọn kho đang hoạt động.");
        if (!await db.Customers.AnyAsync(row => row.CustomerId == input.CustomerId && row.IsActive, ct))
            ModelState.AddModelError(nameof(input.CustomerId), "Chọn khách hàng đang hoạt động.");
        int[] productIds = input.Lines.Select(line => line.ProductId).Distinct().ToArray();
        if (await db.Products.CountAsync(row => row.IsActive && productIds.Contains(row.ProductId), ct) != productIds.Length)
            ModelState.AddModelError(nameof(input.Lines), "Chọn sản phẩm đang hoạt động.");
        if (await db.Products.AnyAsync(row => productIds.Contains(row.ProductId) && row.ListPrice == null, ct))
            ModelState.AddModelError(nameof(input.Lines), "Sản phẩm chưa có giá niêm yết. Quản lý cần cập nhật giá trước khi bán.");
    }
}




