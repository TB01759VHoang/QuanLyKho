using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.PurchaseRead)]
public sealed partial class PurchasesController(WarehouseDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(ListFilter filter, CancellationToken ct)
    {
        if (filter.WarehouseId.HasValue && !Access.CanAccess(User, filter.WarehouseId.Value)) return Forbid();
        await ListQuery.PrepareAsync(db, User, filter, ["NEW", "APPROVED", "PARTIAL", "COMPLETED", "CLOSED", "CANCELLED"], ct);
        var orders = await ReceivingProgress.Orders(db,ct);
        if (!User.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(User);
            orders = orders.Where(row => assigned.Contains(row.WarehouseId));
        }

        if (filter.WarehouseId.HasValue) orders = orders.Where(row => row.WarehouseId == filter.WarehouseId);
        if (!string.IsNullOrWhiteSpace(filter.Status)) orders = orders.Where(row => row.Stage == filter.Status);
        if (!string.IsNullOrWhiteSpace(filter.Search)) orders = orders.Where(row => (row.OrderCode.Contains(filter.Search) || db.Suppliers.Any(supplier => supplier.SupplierId == row.SupplierId && supplier.SupplierName.Contains(filter.Search))));
        if (filter.From.HasValue) orders = orders.Where(row => row.OrderDate >= filter.From.Value);
        if (filter.To.HasValue) orders = orders.Where(row => row.OrderDate <= filter.To.Value);
        var results = from order in orders
                      join supplier in db.Suppliers on order.SupplierId equals supplier.SupplierId
                      join warehouse in db.Warehouses on order.WarehouseId equals warehouse.WarehouseId
                      orderby order.PurchaseOrderId descending
                      select new PurchaseSummary(order.PurchaseOrderId, order.OrderCode, supplier.SupplierName,
                          warehouse.WarehouseName, order.OrderDate, order.Status, order.Stage);
        return View(await ListQuery.PageAsync(results, filter, ct));
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var order = await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(row => row.PurchaseOrderId == id, ct);
        if (order is null) return NotFound();
        if (!Access.CanAccess(User, order.WarehouseId)) return Forbid();

        var supplier = await db.Suppliers.Where(row => row.SupplierId == order.SupplierId)
            .Select(row => row.SupplierName).SingleAsync(ct);
        var warehouse = await db.Warehouses.Where(row => row.WarehouseId == order.WarehouseId)
            .Select(row => row.WarehouseName).SingleAsync(ct);
        var lines = await GetLineSummariesAsync(db, id, ct);
        ViewData["ReceivingStage"]=await (await ReceivingProgress.Orders(db,ct)).Where(r=>r.PurchaseOrderId==id).Select(r=>r.Stage).SingleAsync(ct);
        if(await Dock.Ready(db,ct))ViewData["History"]=await Dock.History(db,id).OrderByDescending(x=>x.EntryId).ToListAsync(ct);
        var receipts = await db.ImportReceipts.Where(row => row.PurchaseOrderId == id)
            .OrderByDescending(row => row.ImportId)
            .Select(row => new ImportSummary(row.ImportId, row.ImportCode, row.ImportDate, row.Status)).ToListAsync(ct);
        var creator=await db.Database.SqlQuery<PurchaseAuthor>($"""
           SELECT TOP(1) l.UserId,u.UserName,l.Details FROM dbo.ActivityLogs l JOIN dbo.Users u ON u.UserId=l.UserId
           WHERE l.TableName='PurchaseOrders' AND l.ActionName='CREATE_PURCHASE' AND l.RecordId={id.ToString()}
           ORDER BY l.ActivityLogId
           """).SingleOrDefaultAsync(ct);
        if(creator!=null)
        {
            ViewData["Creator"]=creator.UserName;
            if(order.Status=="NEW")
                ViewData["Reviewers"]=await db.Database.SqlQuery<string>($"""
                    SELECT DISTINCT u.UserName AS Value FROM dbo.Users u JOIN dbo.UserRoles link ON link.UserId=u.UserId
                    JOIN dbo.Roles r ON r.RoleId=link.RoleId LEFT JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId
                    WHERE u.UserId<>{creator.UserId} AND u.IsActive=1 AND (e.IsActive=1 OR u.EmployeeId IS NULL)
                     AND (r.RoleName='Admin' OR (EXISTS(SELECT 1 FROM dbo.WarehouseEmployees a WHERE a.EmployeeId=u.EmployeeId AND a.WarehouseId={order.WarehouseId})
                      AND EXISTS(SELECT 1 FROM dbo.RolePermissions l JOIN dbo.Permissions p ON p.PermissionId=l.PermissionId
                        WHERE l.RoleId=r.RoleId AND p.PermissionCode={Access.ApprovePurchase})))
                    """).ToArrayAsync(ct);
            ViewData["OverlapReason"]=creator.Details;
            ViewData["IsOwn"]=creator.UserId.ToString()==User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        }
        var approval = await db.Database.SqlQuery<PurchaseApproval>($"""
            SELECT TOP(1) u.UserName Actor, l.CreatedAt
            FROM dbo.ActivityLogs l JOIN dbo.Users u ON u.UserId=l.UserId
            WHERE l.TableName='PurchaseOrders' AND l.ActionName='APPROVE' AND l.RecordId={id.ToString()}
            ORDER BY l.ActivityLogId DESC
            """).SingleOrDefaultAsync(ct);
        if(order.Status is "APPROVED" or "PARTIAL" && await SupplyPlanning.InstalledAsync(db,ct))
        {
            ViewData["ArrivalEnabled"]=true;
            ViewData["ExpectedOn"]=await db.Database.SqlQuery<DateOnly?>($"SELECT ExpectedOn AS Value FROM dbo.PurchaseArrivals WHERE PurchaseOrderId={id}").SingleOrDefaultAsync(ct);
        }
        return View(new PurchaseDetails(order, supplier, warehouse, lines, receipts, DraftVersion.For(order, lines), approval));
    }

    [HttpPost, Authorize(Policy=Access.PurchaseWrite)]
    public async Task<IActionResult> Arrival(int id, DateOnly? expectedOn, bool clear, CancellationToken ct)
    {
        if(!ModelState.IsValid||(!clear && (!expectedOn.HasValue || expectedOn<WarehouseTime.Today)))
        {
            TempData["Error"]="Chọn ngày hẹn từ hôm nay trở đi.";
            return RedirectToAction(nameof(Details),new{id});
        }
        if(!await SupplyPlanning.InstalledAsync(db,ct))return NotFound();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var order=await db.PurchaseOrders.FromSqlInterpolated($"SELECT * FROM dbo.PurchaseOrders WITH(UPDLOCK,HOLDLOCK) WHERE PurchaseOrderId={id}")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if(order is null)return NotFound();
        if(!Access.CanAccess(User,order.WarehouseId)||!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out int actor))return Forbid();
        if(order.Status is not ("APPROVED" or "PARTIAL"))return Conflict();
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.PurchaseArrivals WHERE PurchaseOrderId={id}",ct);
        if(!clear)await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.PurchaseArrivals(PurchaseOrderId,ExpectedOn,ConfirmedBy) VALUES({id},{expectedOn},{actor})",ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
            VALUES({actor},'ARRIVAL','PurchaseOrders',{id.ToString()},{(clear?"Hủy ngày hẹn":expectedOn!.Value.ToString("yyyy-MM-dd"))},SYSUTCDATETIME())
            """,ct);
        await tx.CommitAsync(ct);
        TempData["Success"]="Đã cập nhật ngày hẹn nhập kho.";
        return RedirectToAction(nameof(Details),new{id});
    }

    private sealed record PurchaseAuthor(int UserId,string UserName,string Details);
    private async Task CheckOverlapAsync(PurchaseOrderForm form,CancellationToken ct)
    {
        if(form.WarehouseId<=0||!await SupplyPlanning.HasReceiptsAsync(db,ct))return;
        int[] products=form.Lines.Where(l=>l.ProductId>0).Select(l=>l.ProductId).Distinct().ToArray();
        if(products.Length==0)return;
        var receipts=await SupplyPlanning.Waiting(db).Where(i=>i.WarehouseId==form.WarehouseId&&products.Contains(i.ProductId))
            .Select(i=>i.ImportCode).Distinct().ToListAsync(ct);
        var drafts=await (await SupplyPlanning.Drafts(db,ct)).Where(d=>d.WarehouseId==form.WarehouseId&&products.Contains(d.ProductId))
            .Select(d=>d.OrderCode+" · "+d.OwnerName).Distinct().ToListAsync(ct);
        form.Overlaps=receipts.Select(x=>"Chờ kiểm · "+x).Concat(drafts.Select(x=>"Đơn nháp · "+x)).ToArray();
    }

    [HttpGet, Authorize(Policy = Access.PurchaseWrite), Authorize(Policy = Access.ViewPrices)]
    public async Task<IActionResult> Create(CancellationToken ct, int? supplierId=null, int? planWarehouse=null, int? planProduct=null)
    {
        var input = new PurchaseOrderForm { Lines = [new()], SupplierId=supplierId??0 };
        if (planWarehouse is int warehouse && planProduct is int product)
        {
            if (!Access.Can(User,Access.WarehouseRead) || !Access.CanAccess(User,warehouse)) return Forbid();
            if (!await SupplyPlanning.InstalledAsync(db,ct)) return NotFound();
            var row=await SupplyPlanning.Query(db,WarehouseTime.Today).SingleOrDefaultAsync(r=>r.WarehouseId==warehouse&&r.ProductId==product,ct);
            if (row?.SupplierId is not int supplier || row.Suggested<=0 || !InputNumbers.IsWhole(row.Suggested))
            {
                TempData["Error"]="Nhu cầu đã thay đổi. Hãy xem lại kế hoạch trước khi đặt mua.";
                return RedirectToAction("Index","Supply",new{warehouseId=warehouse});
            }
            supplier=supplierId??supplier;
            var day=WarehouseTime.Today;
            var offer=await (from v in db.ProductSuppliers join s in db.Suppliers on v.SupplierId equals s.SupplierId
                where v.ProductId==product&&s.SupplierId==supplier&&v.IsActive&&s.IsActive&&v.PurchasePrice>0
                &&(v.ValidFrom==null||v.ValidFrom<=day)&&(v.ValidTo==null||v.ValidTo>=day)
                select new VendorChoice(product,supplier,s.SupplierName,v.PurchasePrice??0,v.MinOrderQuantity,v.OrderMultiple,v.LeadTimeDays)).SingleOrDefaultAsync(ct);
            if(offer==null)return Conflict("Báo giá đã thay đổi. Mở lại kế hoạch để chọn nguồn khác.");
            input.WarehouseId=warehouse;
            input.SupplierId=supplier;
            input.Lines=[new OrderLineInput{ProductId=product,Quantity=offer.Buy(row.Target-row.Projected),UnitPrice=offer.PurchasePrice}];
        }
        await CheckOverlapAsync(input,ct);
        return View(await PopulateAsync(input, ct));
    }

    [HttpPost, Authorize(Policy = Access.PurchaseWrite), Authorize(Policy = Access.ViewPrices)]
    public async Task<IActionResult> Create(PurchaseOrderForm input, CancellationToken ct)
    {
        if (input.WarehouseId > 0 && !Access.CanAccess(User, input.WarehouseId))
            return Forbid();

        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT WarehouseId FROM dbo.Warehouses WITH(UPDLOCK,HOLDLOCK) WHERE WarehouseId={input.WarehouseId}",ct);
        await ValidateAsync(input, ct);
        await OrderUnits.ValidateAsync(db, input.Lines, false, ModelState, ct);
        if(!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out int creator))return Forbid();
        await CheckOverlapAsync(input,ct);
        if(input.Overlaps.Length>0&&string.IsNullOrWhiteSpace(input.OverlapReason))
            ModelState.AddModelError(nameof(input.OverlapReason),"Đã có phiếu nhập chờ kiểm hoặc đơn nháp trùng mặt hàng tại kho. Hãy kiểm tra và nêu lý do nếu vẫn cần đặt thêm.");

        if (!ModelState.IsValid)
        {
            await transaction.RollbackAsync(ct);
            return View(await PopulateAsync(input, ct));
        }

        var order = new PurchaseOrder
        {
            OrderCode = input.Code.Trim(),
            WarehouseId = input.WarehouseId,
            SupplierId = input.SupplierId,
            OrderDate = WarehouseTime.Today
        };
        try
        {
            db.PurchaseOrders.Add(order);
            await db.SaveChangesAsync(ct);
            db.PurchaseOrderDetails.AddRange(input.Lines.Select(line => new PurchaseOrderDetail
            {
                PurchaseOrderId = order.PurchaseOrderId, ProductId = line.ProductId,
                Quantity = OrderUnits.BaseQuantity(line.Quantity,line.Unit?.Factor), UnitPrice = line.UnitPrice,
                TransactionUnitId = line.Unit?.UnitId, UnitLabel = line.Unit?.Label, UnitFactor = line.Unit?.Factor
            }));
            await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
                VALUES({creator},'CREATE_PURCHASE','PurchaseOrders',{order.PurchaseOrderId.ToString()},{input.OverlapReason??""},SYSUTCDATETIME())
                """,ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Mã đơn đã tồn tại hoặc danh mục đã thay đổi. Kiểm tra rồi lưu lại.");
            return View(await PopulateAsync(input, ct));
        }
        return RedirectToAction(nameof(Details), new { id = order.PurchaseOrderId });
    }

    [HttpPost, Authorize(Policy = Access.ApprovePurchase)]
    public async Task<IActionResult> Approve(int id, string? version, CancellationToken ct)
    {
        if (!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out int actor)) return Forbid();
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var order = await db.PurchaseOrders.FromSqlInterpolated($"SELECT * FROM dbo.PurchaseOrders WITH (UPDLOCK,HOLDLOCK) WHERE PurchaseOrderId={id}")
            .SingleOrDefaultAsync(ct);
        if (order is null) return NotFound();
        if (!Access.CanAccess(User, order.WarehouseId)) return Forbid();
        var lines = await GetLineSummariesAsync(db, id, ct);
        if (order.Status != "NEW" || lines.Count == 0 || version != DraftVersion.For(order, lines))
        {
            TempData["Error"] = "Đơn mua đã thay đổi hoặc không còn chờ duyệt. Hãy kiểm tra lại nội dung mới.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if(await db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM dbo.ActivityLogs WHERE TableName='PurchaseOrders' AND RecordId={id.ToString()}
            AND ActionName='CREATE_PURCHASE' AND UserId={actor}
            """).AnyAsync(ct))
        {
            TempData["Error"]="Người lập không thể tự duyệt đơn mua. Hãy chuyển người có quyền duyệt khác tại kho hoặc quản trị viên độc lập.";
            return RedirectToAction(nameof(Details),new{id});
        }
        order.Status = "APPROVED";
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
            VALUES ({actor},'APPROVE','PurchaseOrders',{id.ToString()},{version},SYSUTCDATETIME())
            """, ct);
        await transaction.CommitAsync(ct);
        TempData["Success"] = "Đã duyệt đơn mua.";
        return RedirectToAction(nameof(Details), new { id });
    }

    internal static async Task<List<PurchaseLineSummary>> GetLineSummariesAsync(WarehouseDbContext db, int id, CancellationToken ct)
    {
        var result=await (from line in db.PurchaseOrderDetails
         join product in db.Products on line.ProductId equals product.ProductId
         where line.PurchaseOrderId == id
         orderby line.OrderDetailId
         select new PurchaseLineSummary(line.OrderDetailId, product.ProductCode + " · " + product.ProductName,
             line.Quantity, line.UnitPrice,
             db.Set<ReceiptAllocation>().Where(row => row.OrderDetailId == line.OrderDetailId).Sum(row => row.GoodQuantity),
             line.UnitLabel, line.UnitFactor,
             db.Set<ReceiptAllocation>().Where(row => row.OrderDetailId == line.OrderDetailId).Sum(row => row.BadQuantity),
             db.Set<ReceiptAllocation>().Where(row => row.OrderDetailId == line.OrderDetailId && row.BadQuantity > 0).Sum(row => row.Returned))).ToListAsync(ct);

        if(!await Dock.Ready(db,ct))return result;
        var totals=await Dock.Lines(db,id).ToDictionaryAsync(x=>x.OrderDetailId,ct);
        return result.Select(l=>l with {Closed=totals[l.Id].Closed,Waiting=totals[l.Id].Waiting}).ToList();
    }

    private async Task<PurchaseOrderForm> PopulateAsync(PurchaseOrderForm form, CancellationToken ct)
    {
        var warehouses = db.Warehouses.Where(row => row.IsActive);
        if (!User.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(User);
            warehouses = warehouses.Where(row => assigned.Contains(row.WarehouseId));
        }

        form.Warehouses = await warehouses.OrderBy(row => row.WarehouseCode)
            .Select(row => new SelectListItem(row.WarehouseCode + " · " + row.WarehouseName, row.WarehouseId.ToString())).ToListAsync(ct);
        form.Suppliers = await db.Suppliers.Where(row => row.IsActive).OrderBy(row => row.SupplierCode)
            .Select(row => new SelectListItem(row.SupplierCode + " · " + row.SupplierName, row.SupplierId.ToString())).ToListAsync(ct);
        form.Products = await db.Products.Where(row => row.IsActive).OrderBy(row => row.ProductCode)
            .Select(row => new SelectListItem(row.ProductCode + " · " + row.ProductName, row.ProductId.ToString())).ToListAsync(ct);
        form.UnitChoices = await OrderUnits.ChoicesAsync(db, false, ct);
        return form;
    }

    private async Task ValidateAsync(PurchaseOrderForm input, CancellationToken ct)
    {
        if (input.Lines.Count is < 1 or > 50 || input.Lines.Any(line =>
                line.ProductId <= 0 || line.Quantity <= 0 || !DocumentRules.IsAmount(line.Quantity)
                    || line.UnitPrice<=0 || !DocumentRules.IsAmount(line.UnitPrice)))
        {
            ModelState.AddModelError(nameof(input.Lines), "Nhập từ 1 đến 50 dòng hợp lệ. Số lượng và đơn giá phải là số nguyên dương.");
        }
        if (!await db.Warehouses.AnyAsync(row => row.WarehouseId == input.WarehouseId && row.IsActive, ct))
            ModelState.AddModelError(nameof(input.WarehouseId), "Chọn kho đang hoạt động.");
        if (!await db.Suppliers.AnyAsync(row => row.SupplierId == input.SupplierId && row.IsActive, ct))
            ModelState.AddModelError(nameof(input.SupplierId), "Chọn nhà cung cấp đang hoạt động.");
        int[] productIds = input.Lines.Select(line => line.ProductId).Distinct().ToArray();
        if (await db.Products.CountAsync(row => row.IsActive && productIds.Contains(row.ProductId), ct) != productIds.Length)
            ModelState.AddModelError(nameof(input.Lines), "Chọn sản phẩm đang hoạt động cho tất cả các dòng.");

    }
}




