using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed record SalesJob(int SalesOrderId,string OrderCode,int WarehouseId,bool Failed,string? LastStep,DateTime? DueAt);
[Authorize]
public sealed partial class HomeController(WarehouseDbContext db, DepartmentRequestGate gate, DepartmentRequestService requests) : Controller
{
    [HttpGet, ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(int? warehouseId, CancellationToken ct, int days=30)
    {
        if (warehouseId.HasValue && !Access.CanAccess(User, warehouseId.Value)) return Forbid();
        int[] assigned = Access.AssignedWarehouses(User);
        bool admin = User.IsInRole(Access.Admin);
        bool financeOnly=!admin&&Access.Can(User,Access.Audit)&&!Access.Can(User,Access.Receive)&&!Access.Can(User,Access.Export)&&!Access.Can(User,Access.PurchaseWrite)&&!Access.Can(User,Access.PostImport);
        bool warehouseRead = Access.Can(User, Access.WarehouseRead)&&!financeOnly;
        bool purchaseRead = Access.Can(User, Access.PurchaseRead);
        bool salesRead = Access.Can(User, Access.SalesRead);
        if(!admin&&User.HasClaim(Access.PermissionClaim,Access.Drive)&&User.FindAll(Access.PermissionClaim).All(c=>c.Value==Access.Drive))
            return RedirectToAction("Index","Drivers");
        bool personalSales=salesRead&&!admin&&Access.Can(User,Access.SalesWrite)&&
            (User.IsInRole(Access.SalesRepresentative)||!Access.Can(User,Access.Export)&&!Access.Can(User,Access.PostExport));
        bool salesDesk=personalSales&&!Access.Can(User,Access.Export)&&!Access.Can(User,Access.PostExport);
        bool buyer=purchaseRead&&!admin&&Access.Can(User,Access.PurchaseWrite)&&
            (User.IsInRole("Nhân viên mua hàng")||!Access.Can(User,Access.Receive)&&!Access.Can(User,Access.ApprovePurchase));
        var visibleWarehouses = db.Warehouses.Where(row => admin || assigned.Contains(row.WarehouseId));
        var choices = await visibleWarehouses.OrderBy(row => row.WarehouseCode)
            .Select(row => new SelectListItem(row.WarehouseCode + " · " + row.WarehouseName, row.WarehouseId.ToString())).ToListAsync(ct);
        if (warehouseId.HasValue) visibleWarehouses = visibleWarehouses.Where(row => row.WarehouseId == warehouseId);
        int[] warehouseIds = await visibleWarehouses.Select(row => row.WarehouseId).ToArrayAsync(ct);
        var kinds=DispatchLog.Kinds(User,gate.IsEnabled);
        if(kinds.Length>0&&await DispatchLog.Ready(db,ct)){
            var now=DateTime.UtcNow;
            var today=WarehouseTime.StartUtc(WarehouseTime.Today);
            ViewData["Overdue"]=await DispatchLog.Queue(db,User,kinds)
                .Where(j=>warehouseIds.Contains(j.WarehouseId)&&j.DueAt!=null&&j.DueAt<(j.Kind=="delivery"?today:now))
                .OrderBy(j=>j.DueAt).ThenBy(j=>j.NoteId).Take(3).ToArrayAsync(ct);
        }
        if(personalSales&&Access.Can(User,Access.SalesPrices)){
            var seller=int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
            ViewData["DraftSale"]=await db.SalesOrders.Where(s=>warehouseIds.Contains(s.WarehouseId)&&s.CreatedByUserId==seller&&s.Status=="NEW")
                .OrderByDescending(s=>s.SalesOrderId).Select(s=>new {s.SalesOrderId,s.OrderCode}).FirstOrDefaultAsync(ct) is {} draft
                ?(draft.SalesOrderId,draft.OrderCode):null;
        }
        var imports = db.ImportReceipts.Where(row => warehouseIds.Contains(row.WarehouseId) && row.Status == "CHECKING");
        var exports = db.ExportReceipts.Where(row => warehouseIds.Contains(row.WarehouseId) && row.Status == "APPROVED");
        if(personalSales&&await DeliveryRecovery.Ready(db,ct))
        {
            int me=int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
            var jobs=db.Database.SqlQuery<SalesJob>($"""
                SELECT s.SalesOrderId,s.OrderCode,s.WarehouseId,CONVERT(bit,CASE WHEN f.Failed=1 AND f.DueAt IS NULL THEN 1 ELSE 0 END) Failed,
                    CASE WHEN f.Failed=1 THEN 'RETRY' ELSE n.Step END LastStep,
                    CASE WHEN f.Failed=1 THEN f.DueAt ELSE n.DueAt END DueAt
                FROM dbo.SalesOrders s
                OUTER APPLY(SELECT TOP (1) 1 Failed,retry.DueAt FROM dbo.ExportReceipts x JOIN dbo.Deliveries d ON d.ExportId=x.ExportId
                    OUTER APPLY(SELECT TOP(1) DueAt FROM dbo.DispatchNotes
                        WHERE Kind='delivery' AND DocumentId=d.DeliveryId ORDER BY NoteId DESC) retry
                    WHERE x.SalesOrderId=s.SalesOrderId AND d.DeliveryStatus='FAILED'
                    AND NOT EXISTS(SELECT 1 FROM dbo.FailedReturns r WHERE r.DeliveryId=d.DeliveryId) ORDER BY retry.DueAt,d.DeliveryId) f
                OUTER APPLY(SELECT TOP (1) Step,DueAt FROM dbo.DispatchNotes n WHERE n.Kind='sale' AND n.DocumentId=s.SalesOrderId ORDER BY NoteId DESC) n
                WHERE s.CreatedByUserId={me} AND (f.Failed=1 OR (s.Status IN('APPROVED','PREPARING')
                 AND EXISTS(SELECT 1 FROM dbo.SalesOrderDetails l LEFT JOIN dbo.SalesReservations r ON r.SalesOrderDetailId=l.SalesOrderDetailId
                    WHERE l.SalesOrderId=s.SalesOrderId AND l.Quantity-ISNULL(r.Cancelled,0)>
                        ISNULL((SELECT SUM(t.Quantity) FROM dbo.ExportDetails t JOIN dbo.ExportReceipts e ON e.ExportId=t.ExportId
                                WHERE e.Status='COMPLETED' AND t.SalesOrderDetailId=l.SalesOrderDetailId),0))))
                """).Where(j=>warehouseIds.Contains(j.WarehouseId));
            ViewData["SalesJobs"]=await jobs.OrderByDescending(j=>j.Failed).ThenBy(j=>j.DueAt).ThenBy(j=>j.SalesOrderId).ToArrayAsync(ct);
        }
        if(salesDesk)salesRead=false;
        ViewData["SalesQueue"]=salesRead;
        int pendingImports = purchaseRead ? await imports.CountAsync(ct) : 0;
        int pendingExports = salesRead ? await exports.CountAsync(ct) : 0;
        var documents = new List<PendingDocument>();
        if (purchaseRead)
            documents.AddRange(await (from row in imports join warehouse in db.Warehouses on row.WarehouseId equals warehouse.WarehouseId
                                      orderby row.ImportId descending
                                      select new PendingDocument("Imports", row.ImportId, row.ImportCode, warehouse.WarehouseCode, row.Status)).Take(8).ToListAsync(ct));
        if (salesRead)
            documents.AddRange(await (from row in exports join warehouse in db.Warehouses on row.WarehouseId equals warehouse.WarehouseId
                                      orderby row.ExportId descending
                                      select new PendingDocument("Exports", row.ExportId, row.ExportCode, warehouse.WarehouseCode, row.Status)).Take(8).ToListAsync(ct));
        StockActivity? activity=null;
        if(warehouseRead&&(!buyer||Access.Can(User,Access.Receive)||Access.Can(User,Access.DepartmentIssue)))
        {
            if(days is not (7 or 30 or 90))days=30;
            var today=WarehouseTime.Today;
            var start=WarehouseTime.StartUtc(today.AddDays(1-days));
            var end=WarehouseTime.EndUtc(today);
            // Count a posting once per movement type, even if it spans several SKUs or bins.
            var series=await db.StockHistory.AsNoTracking()
                .Where(h=>warehouseIds.Contains(h.WarehouseId)&&h.ChangedAt>=start&&h.ChangedAt<end)
                .GroupBy(h=>new {Day=h.ChangedAt.AddHours(7).Date,ChangeType=h.ChangeType=="IMPORT_QUARANTINE"?"IMPORT":h.ChangeType})
                .Select(g=>new DailyPosting(g.Key.Day,g.Key.ChangeType,g.Select(h=>h.PostingId).Distinct().Count()))
                .ToListAsync(ct);
            activity=StockActivity.Build(today,days,series);
        }
        List<LowStockRow> lowStock = [];
        if (warehouseRead && await SupplyPlanning.InstalledAsync(db,ct))
        {
            if(await StockBand.Installed(db,ct))
                ViewData["StockBands"]=await StockBand.Query(db).Where(r=>warehouseIds.Contains(r.WarehouseId))
                    .GroupBy(r=>r.Band).Select(g=>new {Band=g.Key,Total=g.Count()}).ToDictionaryAsync(g=>g.Band,g=>g.Total,ct);
            lowStock = await SupplyPlanning.Query(db,WarehouseTime.Today)
                .Where(r=>warehouseIds.Contains(r.WarehouseId) && r.Minimum>0 && r.Eligible<r.Minimum)
                .OrderBy(r=>r.WarehouseCode).ThenBy(r=>r.ProductCode)
                .Select(r=>new LowStockRow(r.WarehouseId,r.ProductId,r.WarehouseCode,r.ProductCode,r.Eligible,r.Minimum))
                .Take(20).ToListAsync(ct);
        }
        else if (warehouseRead)
            lowStock = await (from warehouse in visibleWarehouses
                              from product in db.Products
                              where warehouse.IsActive && product.IsActive && product.MinStock > 0
                              let quantity = (from stock in db.Stock join location in db.WarehouseLocations on stock.LocationId equals location.LocationId
                                              where stock.WarehouseId == warehouse.WarehouseId && stock.ProductId == product.ProductId && !location.IsQuarantine && location.IsActive
                                              select stock.Quantity).Sum()
                              where quantity < product.MinStock
                              orderby warehouse.WarehouseCode, product.ProductCode
                              select new LowStockRow(warehouse.WarehouseId, product.ProductId, warehouse.WarehouseCode, product.ProductCode, quantity, product.MinStock)).Take(20).ToListAsync(ct);
        int productCount = Access.Can(User, Access.CatalogRead) ? await db.Products.CountAsync(row => row.IsActive, ct) : 0;
        bool showRequests=gate.IsEnabled && Access.Can(User,Access.DepartmentRead) && User.HasClaim(c=>c.Type==Access.EmployeeClaim);
        Dictionary<string,int> requestsByStatus=[];
        int requestCount=0;
        List<PendingDocument> tasks=[];
        IQueryable<DepartmentRequest>? work=null;
        if (showRequests)
        {
            var visible=await requests.VisibleAsync(User,ct);
            if(warehouseId.HasValue)visible=visible.Where(r=>r.WarehouseId==warehouseId);
            requestsByStatus=await visible.GroupBy(r=>r.Status).Select(g=>new {Status=g.Key,Total=g.Count()})
                .ToDictionaryAsync(g=>g.Status,g=>g.Total,ct);
            work=await requests.WorkAsync(User,ct);
            if(warehouseId.HasValue) work=work.Where(r=>r.WarehouseId==warehouseId);
            requestCount=await work.CountAsync(ct);
            tasks=await (from r in work join w in db.Warehouses on r.WarehouseId equals w.WarehouseId
                         orderby r.CreatedAt, r.RequestId
                         select new PendingDocument("DepartmentRequests",r.RequestId,r.RequestCode,w.WarehouseCode,r.Status))
                .Take(6).ToListAsync(ct);
        }
        // Interleave queues so that a full page of receipts never hides all exports.
        var ordered=documents.GroupBy(d=>d.Controller).SelectMany(g=>g.Select((d,i)=>(Document:d,Index:i)))
            .OrderBy(x=>x.Index).Select(x=>x.Document).ToList();
        var dashboard=new DashboardModel(warehouseId, choices, productCount, choices.Count,
            pendingImports, pendingExports, lowStock, ordered,showRequests,requestCount,tasks)
            {Activity=activity,RequestsByStatus=requestsByStatus};
        await AddWorkCharts(dashboard,warehouseIds,personalSales,buyer,work,ct);
        if(await WorkDesk.Ready(db,ct))
            ViewData["WorkSummary"]=await HttpContext.RequestServices.GetRequiredService<WorkDesk>().Board(User,ct);
        return View(dashboard);
    }

    [AllowAnonymous, ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() =>
        View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
}
