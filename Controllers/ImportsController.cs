using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.PurchaseRead)]
public sealed partial class ImportsController(WarehouseDbContext db, StockPostingService posting) : Controller
{
    [HttpGet, Authorize(Policy = Access.Receive)]
    public async Task<IActionResult> Create(int orderId, CancellationToken ct)
    {
        var order = await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(row => row.PurchaseOrderId == orderId, ct);
        if (order is null) return NotFound();
        if (!Access.CanAccess(User, order.WarehouseId)) return Forbid();
        if (order.Status is not ("APPROVED" or "PARTIAL")) return Conflict();

        var input = await PopulateAsync(new CreateImportForm(), order, ct);
        input.Lines = input.OrderLines.Select(line => new ImportLineInput { OrderDetailId = line.Id }).ToList();
        return View(input);
    }

    [HttpPost, Authorize(Policy = Access.Receive)]
    public async Task<IActionResult> Create(int orderId, CreateImportForm input, CancellationToken ct)
    {
        var order = await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(row => row.PurchaseOrderId == orderId, ct);
        if (order is null) return NotFound();
        if (!Access.CanAccess(User, order.WarehouseId) || !TryEmployee(out int employeeId)) return Forbid();
        if (order.Status is not ("APPROVED" or "PARTIAL")) return Conflict();

        await PopulateAsync(input, order, ct);
        var requested = ValidateLines(input);

        if (!ModelState.IsValid)
        {
            NormalizeLines(input);
            return View(input);
        }

        var sourceSummaries = input.OrderLines.ToDictionary(line => line.Id);
        var originalLines = await db.PurchaseOrderDetails.Where(line => line.PurchaseOrderId == orderId)
            .ToDictionaryAsync(line => line.OrderDetailId, ct);
        var receipt = new ImportReceipt
        {
            ImportCode = input.Code.Trim(), WarehouseId = order.WarehouseId, SupplierId = order.SupplierId,
            PurchaseOrderId = orderId, CreatedBy = employeeId, ImportDate = DateTime.UtcNow
        };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            bool dock=await Dock.Ready(db,ct);
            if(dock)
            {
                await Dock.Lock(db,orderId,ct);
                var current=await Dock.Lines(db,orderId).ToDictionaryAsync(x=>x.OrderDetailId,ct);
                if(requested.GroupBy(x=>x.OrderDetailId).Any(g=>!current.TryGetValue(g.Key,out var l)||
                    g.Sum(x=>OrderUnits.BaseQuantity(x.Quantity,sourceSummaries[g.Key].ReceivingFactor))>l.Remaining-l.Waiting))
                    ModelState.AddModelError("","Lượng này đang chờ kiểm hoặc vượt phần còn được nhận. Đối chiếu đơn mua.");
                if(!string.IsNullOrWhiteSpace(input.Waybill)&&string.IsNullOrWhiteSpace(input.SplitReason))
                {
                    var matches=await db.Database.SqlQuery<int>($"""
                        SELECT e.ImportId AS Value FROM dbo.IncomingEvidence e WITH(UPDLOCK,HOLDLOCK)
                        JOIN dbo.ImportReceipts r ON r.ImportId=e.ImportId
                        WHERE e.SupplierId={order.SupplierId} AND e.Waybill={input.Waybill.Trim()} AND r.Status<>'CANCELLED'
                        """).ToListAsync(ct);
                    if(matches.Count>0)
                    {
                        var today=WarehouseTime.Today;
                        var prior=await (from receiptBefore in db.ImportReceipts.AsNoTracking() join det in db.ImportDetails on receiptBefore.ImportId equals det.ImportId
                            where matches.Contains(receiptBefore.ImportId)&&receiptBefore.WarehouseId==order.WarehouseId
                            select new{receiptBefore.ImportId,receiptBefore.ImportDate,det.ProductId,det.Quantity}).ToArrayAsync(ct);
                        var totals=requested.GroupBy(l=>originalLines[l.OrderDetailId].ProductId).Select(g=>
                           (Product:g.Key,Amount:g.Sum(l=>OrderUnits.BaseQuantity(l.Quantity,sourceSummaries[l.OrderDetailId].ReceivingFactor)))).OrderBy(x=>x.Product);
                        var warnings=prior.GroupBy(r=>r.ImportId).Select(g=>
                            (Id:g.Key,SameDay:WarehouseTime.Day(g.First().ImportDate)==today,SameItems:totals.SequenceEqual(
                                g.GroupBy(l=>l.ProductId).Select(l=>(l.Key,l.Sum(r=>r.Quantity))).OrderBy(x=>x.Key)))).OrderByDescending(x=>x.SameDay&&x.SameItems).ThenByDescending(x=>x.Id).ToArray();
                        ViewData["Duplicates"]=warnings;
                        ModelState.AddModelError("Waybill","Chứng từ này đã có phiếu nhập. Nếu giao tách chuyến, ghi rõ lý do.");
                    }
                }
                if(!ModelState.IsValid){NormalizeLines(input);return View(input);}
            }
            db.ImportReceipts.Add(receipt);
            await db.SaveChangesAsync(ct);
            if(dock&&!string.IsNullOrWhiteSpace(input.Waybill))
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.IncomingEvidence(ImportId,SupplierId,Waybill,Reason) VALUES({receipt.ImportId},{order.SupplierId},{input.Waybill.Trim()},{input.SplitReason})
                    """,ct);
            db.ImportDetails.AddRange(requested.Select(line => new ImportDetail
            {
                ImportId = receipt.ImportId, PurchaseOrderId = orderId, OrderDetailId = line.OrderDetailId,
                WarehouseId = order.WarehouseId, LocationId = line.LocationId,
                ProductId = originalLines[line.OrderDetailId].ProductId, Quantity = OrderUnits.BaseQuantity(line.Quantity, sourceSummaries[line.OrderDetailId].ReceivingFactor),
                UnitCost = originalLines[line.OrderDetailId].UnitPrice
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Mã phiếu đã tồn tại hoặc dữ liệu đơn mua đã thay đổi.");
            NormalizeLines(input);
            return View(input);
        }
        return RedirectToAction(nameof(Details), new { id = receipt.ImportId });
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var receipt = await db.ImportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ImportId == id, ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId)) return Forbid();
        return View(await ReadDetailsAsync(receipt, Guid.NewGuid(), ct));
    }

    [HttpPost, Authorize(Policy = Access.Inspect)]
    public async Task<IActionResult> Inspect(int id, ImportInspectionForm input, CancellationToken ct)
    {
        var receipt = await db.ImportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ImportId == id, ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId) || !TryEmployee(out int employeeId)) return Forbid();
        if (receipt.Status != "CHECKING") return Conflict();

        var lines = await db.ImportDetails.Where(line => line.ImportId == id).AsNoTracking()
            .ToDictionaryAsync(line => line.ImportDetailId, ct);
        var quarantine = await db.WarehouseLocations.Where(row => row.WarehouseId == receipt.WarehouseId && row.IsActive && row.IsQuarantine)
            .Select(row => row.LocationId).ToListAsync(ct);
        bool validLines = lines.Count > 0 && input.Lines.Count == lines.Count
            && input.Lines.Select(line => line.ImportDetailId).Distinct().Count() == lines.Count
            && input.Lines.All(line => lines.TryGetValue(line.ImportDetailId, out var original)
                && DocumentRules.IsAmount(line.GoodQuantity) && DocumentRules.IsAmount(line.BadQuantity)
                && line.GoodQuantity + line.BadQuantity == original.Quantity
                && (line.BadQuantity == 0 || line.QuarantineLocationId is int location && quarantine.Contains(location)));
        if (!validLines || !ModelState.IsValid)
        {
            if(ModelState.IsValid&&await NotesReady(ct)&&lines.Count==input.Lines.Count&&
                input.Lines.Select(l=>l.ImportDetailId).Distinct().Count()==lines.Count&&
                input.Lines.All(l=>lines.TryGetValue(l.ImportDetailId,out var original)&&l.GoodQuantity>=0&&l.BadQuantity>=0&&l.GoodQuantity+l.BadQuantity==original.Quantity)&&
                input.Lines.Any(l=>l.BadQuantity>0&&(l.QuarantineLocationId==null||!quarantine.Contains(l.QuarantineLocationId.Value))))
            {
                string draft=System.Text.Json.JsonSerializer.Serialize(input);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE dbo.InspectionNotes WITH(UPDLOCK,HOLDLOCK) SET Draft={draft},ReportedAt=SYSUTCDATETIME() WHERE ImportId={id} AND Inspector={InspectorId};
                    IF @@ROWCOUNT=0 INSERT dbo.InspectionNotes(ImportId,Inspector,Draft) VALUES({id},{InspectorId},{draft});
                    """,ct);
                TempData["Error"]="Đã lưu tạm số đếm. Quản lý thấy yêu cầu bố trí ô cách ly trên danh sách chờ kiểm. Chọn ô hợp lệ để lưu biên bản.";
                return RedirectToAction(nameof(Details),new{id});
            }
            TempData["Error"] = "Tổng số đạt và lỗi phải bằng số trên từng dòng. Hàng lỗi cần chọn ô cách ly đang hoạt động của kho nhận.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var check = new ImportCheck
        {
            ImportId = id, CheckedBy = employeeId, CheckDate = DateTime.UtcNow, Note = input.Note,
            Result = input.Lines.All(line => line.BadQuantity == 0) ? "PASS"
                : input.Lines.All(line => line.GoodQuantity == 0) ? "FAIL" : "PARTIAL"
        };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            db.ImportChecks.Add(check);
            await db.SaveChangesAsync(ct);
            db.ImportCheckDetails.AddRange(input.Lines.Select(line => new ImportCheckDetail
            {
                ImportCheckId = check.ImportCheckId, ImportId = id, ImportDetailId = line.ImportDetailId,
                GoodQuantity = line.GoodQuantity, BadQuantity = line.BadQuantity,
                QuarantineLocationId = line.BadQuantity > 0 ? line.QuarantineLocationId : null
            }));
            await db.SaveChangesAsync(ct);
            if(await NotesReady(ct))
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.InspectionNotes WHERE ImportId={id} AND Inspector={InspectorId}",ct);
            await transaction.CommitAsync(ct);
            TempData["Success"] = "Đã lưu biên bản kiểm hàng.";
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            TempData["Error"] = "Phiếu nhập đã thay đổi. Mở lại để kiểm tra.";
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Policy = Access.PostImport)]
    public async Task<IActionResult> Post(int id, Guid requestId, CancellationToken ct,int? reviewed=null)
    {
        var receipt = await db.ImportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ImportId == id, ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId) || !TryEmployee(out int employeeId)) return Forbid();
        if (requestId == Guid.Empty) return BadRequest();

        try
        {
            if(await Dock.Ready(db,ct)&&receipt.Status=="CHECKING")
            {
                var ids=await db.ImportChecks.Where(c=>c.ImportId==id).OrderByDescending(c=>c.ImportCheckId).Select(c=>c.ImportCheckId).Take(2).ToListAsync(ct);
                if(ids.Count==1)reviewed??=ids[0];
                if(ids.Count==0||reviewed!=ids[0])return Conflict("Biên bản kiểm hàng đã đổi. Mở lại phiếu trước khi chốt.");
                if(!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out var actor))return Forbid();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.ReceivingReviews(RequestId,ImportId,ImportCheckId,Actor)
                    SELECT {requestId},{id},{reviewed},{actor}
                    WHERE NOT EXISTS(SELECT 1 FROM dbo.ReceivingReviews WITH(UPDLOCK,HOLDLOCK) WHERE RequestId={requestId})
                    """,ct);
            }
            await posting.PostAsync("IMPORT", id, employeeId, requestId, ct);
            TempData["Success"] = "Phiếu nhập đã được ghi sổ.";
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (SqlException error) when (StockPostingService.IsUserConflict(error.Number))
        {
            ModelState.AddModelError("", StockPostingService.MessageFor(error));
            return View(nameof(Details), await ReadDetailsAsync(receipt, error.Number==53701?Guid.NewGuid():requestId, ct));
        }
    }

    private bool TryEmployee(out int employeeId) => int.TryParse(User.FindFirst(Access.EmployeeClaim)?.Value, out employeeId);

    private async Task<CreateImportForm> PopulateAsync(CreateImportForm input, PurchaseOrder order, CancellationToken ct)
    {
        input.OrderId = order.PurchaseOrderId;
        input.OrderCode = order.OrderCode;
        input.OrderLines = await PurchasesController.GetLineSummariesAsync(db, order.PurchaseOrderId, ct);
        input.Locations = await db.WarehouseLocations.Where(row => row.WarehouseId == order.WarehouseId && row.IsActive && !row.IsQuarantine)
            .OrderBy(row => row.LocationCode)
            .Select(row => new SelectListItem(row.LocationCode, row.LocationId.ToString())).ToListAsync(ct);
        return input;
    }

    private void NormalizeLines(CreateImportForm input)
    {
        var attempted = input.Lines.ToLookup(line => line.OrderDetailId);
        var sources = input.OrderLines.DistinctBy(line => line.Id).ToList();
        var display = sources.SelectMany(source => attempted[source.Id].DefaultIfEmpty(new ImportLineInput { OrderDetailId = source.Id })
            .Select(line => (Source: source, Input: line))).ToList();
        bool sameOrder = input.Lines.Select(line => line.OrderDetailId).SequenceEqual(display.Select(row => row.Source.Id));
        input.OrderLines = display.Select(row => row.Source).ToList();
        input.Lines = display.Select(row => row.Input).ToList();
        if (!sameOrder)
            foreach (string key in ModelState.Keys.Where(key => key.StartsWith("Lines[", StringComparison.Ordinal)).ToArray())
                ModelState.Remove(key);
    }
    private async Task<ReceiptDetails> ReadDetailsAsync(ImportReceipt receipt, Guid requestId, CancellationToken ct)
    {
        int id = receipt.ImportId;
        var warehouse = await db.Warehouses.Where(row => row.WarehouseId == receipt.WarehouseId)
            .Select(row => row.WarehouseName).SingleAsync(ct);
        var lines = await (from line in db.ImportDetails
                           join product in db.Products on line.ProductId equals product.ProductId
                           join unit in db.Units on product.UnitId equals unit.UnitId
                           join location in db.WarehouseLocations on line.LocationId equals location.LocationId
                           where line.ImportId == id
                           orderby line.ImportDetailId
                           select new ReceiptLineSummary(line.ImportDetailId, product.ProductName, location.LocationCode, line.Quantity, unit.UnitName)).ToListAsync(ct);
        var checks = await db.ImportChecks.AsNoTracking().Where(row => row.ImportId == id)
            .OrderByDescending(row => row.ImportCheckId).ToListAsync(ct);
        var postingId = await db.StockPostings.Where(row => row.ImportId == id)
            .Select(row => (long?)row.PostingId).SingleOrDefaultAsync(ct);
        var quality = new List<ReceiptQualityLine>();
        if (postingId is not null)
        {
            quality = await (from row in db.Set<ReceiptAllocation>()
                             where row.ImportId == id
                             select new ReceiptQualityLine(row.ImportDetailId, row.GoodQuantity, row.BadQuantity,
                                 db.WarehouseLocations.Where(location => location.LocationId == row.QuarantineLocationId)
                                     .Select(location => location.LocationCode).FirstOrDefault(), row.Returned)).ToListAsync(ct);
        }
        else if (checks.FirstOrDefault() is { } latest)
        {
            quality = await (from row in db.ImportCheckDetails
                             where row.ImportCheckId == latest.ImportCheckId
                             select new ReceiptQualityLine(row.ImportDetailId, row.GoodQuantity, row.BadQuantity,
                                 db.WarehouseLocations.Where(location => location.LocationId == row.QuarantineLocationId)
                                     .Select(location => location.LocationCode).FirstOrDefault(), 0)).ToListAsync(ct);
        }
        var quarantine = await db.WarehouseLocations.Where(row => row.WarehouseId == receipt.WarehouseId && row.IsActive && row.IsQuarantine)
            .OrderBy(row => row.LocationCode).Select(row => new SelectListItem(row.LocationCode, row.LocationId.ToString())).ToListAsync(ct);
        if(Access.Can(User,Access.Inspect)&&receipt.Status=="CHECKING"&&await NotesReady(ct))
        {
            var draft=await db.Database.SqlQuery<string>($"SELECT Draft AS Value FROM dbo.InspectionNotes WHERE ImportId={id} AND Inspector={InspectorId}").SingleOrDefaultAsync(ct);
            if(draft!=null)ViewData["Draft"]=System.Text.Json.JsonSerializer.Deserialize<ImportInspectionForm>(draft);
        }
        if(checks.Count>1)ViewData["Versions"]=await db.ImportCheckDetails.AsNoTracking().Where(c=>c.ImportId==id).ToArrayAsync(ct);
        return new ReceiptDetails(receipt, warehouse, lines, checks, postingId, requestId, quality, quarantine);
    }

    private List<ImportLineInput> ValidateLines(CreateImportForm input)
    {
        var requested = input.Lines.Where(line => line.Quantity != 0 || line.LocationId > 0).ToList();
        if (requested.Count is < 1 or > 50)
            ModelState.AddModelError("", "Chọn từ 1 đến 50 dòng của đơn.");
        var orderLines = input.OrderLines.ToDictionary(line => line.Id);
        var validLocations = input.Locations.Select(location => location.Value).ToHashSet();
        if (requested.Any(line => !orderLines.TryGetValue(line.OrderDetailId, out var original) ||
                !OrderUnits.TryConvert(line.Quantity, original.ReceivingFactor, out var amount) || amount > original.Remaining ||
                !validLocations.Contains(line.LocationId.ToString())))
        {
            ModelState.AddModelError("", "Dòng nhập phải thuộc đơn, số lượng trong phần còn lại và vị trí thuộc đúng kho đang hoạt động.");
        }

        if (requested.All(line => DocumentRules.IsAmount(line.Quantity)) &&
            requested.GroupBy(line => line.OrderDetailId).Any(group => orderLines.TryGetValue(group.Key, out var original) &&
                group.Sum(line => line.Quantity) > OrderUnits.DisplayQuantity(original.Remaining, original.ReceivingFactor)))
            ModelState.AddModelError("", "Tổng lượng nhập phân bổ cho cùng dòng đơn vượt phần còn lại.");
        return requested;
    }
}



