using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.WarehouseRead)]
public sealed partial class ReturnsController(WarehouseDbContext db, StockPostingService posting,
    LotCustomerReturnDraftService customerLotDraft,LotSupplierReturnDraftService supplierLotDraft,
    ReturnLotHttpGate lotReturnGate,ILogger<ReturnsController> logger) : Controller
{
    private static bool ValidKind(string kind) => kind is "customer" or "supplier";

    [HttpGet]
    public async Task<IActionResult> Index(ListFilter filter, string kind = "customer", CancellationToken ct = default, string? sourceCode = null, string? follow = null)
    {
        if (!ValidKind(kind)) return NotFound();
        if (filter.WarehouseId.HasValue && !Access.CanAccess(User, filter.WarehouseId.Value)) return Forbid();
        await ListQuery.PrepareAsync(db, User, filter, ["NEW", "APPROVED", "COMPLETED", "CANCELLED"], ct);
        int[] assigned = Access.AssignedWarehouses(User);
        bool admin = User.IsInRole(Access.Admin);
        ListPage<ReturnSummary> page;
        sourceCode=sourceCode?.Trim();
        if(sourceCode?.Length>100)sourceCode=sourceCode[..100];
        ViewData["SourceCode"]=sourceCode;
        bool enabled=await FollowReady(ct);
        var work=WorkLines(kind);
        IQueryable<int>? matches=null;
        if(enabled)
        {
            ViewData["ReturnFilter"]=follow??"";
            matches=follow switch
            {
                "refund"=>work.Where(x=>x.RefundOpen>0).Select(x=>x.DocumentId),
                "exchange"=>work.Where(x=>x.ExchangeOpen>0).Select(x=>x.DocumentId),
                "damage"=>work.Where(x=>x.Damaged&&x.Linked<x.Quantity).Select(x=>x.DocumentId),
                "linked"=>work.Where(x=>x.Linked>0).Select(x=>x.DocumentId),
                "unplanned"=>work.Where(x=>x.Quantity>x.RefundOpen+x.Refunded+x.ExchangeOpen+x.Exchanged).Select(x=>x.DocumentId),
                _=>null
            };
        }
        List<ReturnSource> sources;
        if (kind == "customer")
        {
            var returns = db.SalesReturns.Where(row => admin || assigned.Contains(row.WarehouseId));
            if(matches!=null)returns=returns.Where(x=>matches.Contains(x.SalesReturnId));
            if (filter.WarehouseId.HasValue) returns = returns.Where(row => row.WarehouseId == filter.WarehouseId);
            if (!string.IsNullOrWhiteSpace(filter.Search)) returns = returns.Where(row => row.ReturnCode.Contains(filter.Search));
            if (!string.IsNullOrWhiteSpace(filter.Status)) returns = returns.Where(row => row.Status == filter.Status);
            if (filter.From.HasValue) returns = returns.Where(row => row.ReturnDate >= WarehouseTime.StartUtc(filter.From.Value));
            if (filter.To.HasValue) returns = returns.Where(row => row.ReturnDate < WarehouseTime.EndUtc(filter.To.Value));
            var rows = from row in returns
                       join warehouse in db.Warehouses on row.WarehouseId equals warehouse.WarehouseId
                       orderby row.SalesReturnId descending
                       select new ReturnSummary(row.SalesReturnId, row.ReturnCode, warehouse.WarehouseCode, row.ReturnDate, row.Status);
            page = await ListQuery.PageAsync(rows, filter, ct);
            sources = await db.ExportReceipts.Where(row => row.Status == "COMPLETED" && (admin || assigned.Contains(row.WarehouseId))
                    && (!filter.WarehouseId.HasValue || row.WarehouseId==filter.WarehouseId)
                    && (sourceCode==null || row.ExportCode.Contains(sourceCode)))
                .OrderByDescending(row => row.ExportId).Take(50).Select(row => new ReturnSource(row.ExportId, row.ExportCode)).ToListAsync(ct);
        }
        else
        {
            var returns = db.PurchaseReturns.Where(row => admin || assigned.Contains(row.WarehouseId));
            if(matches!=null)returns=returns.Where(x=>matches.Contains(x.PurchaseReturnId));
            if (filter.WarehouseId.HasValue) returns = returns.Where(row => row.WarehouseId == filter.WarehouseId);
            if (!string.IsNullOrWhiteSpace(filter.Search)) returns = returns.Where(row => row.ReturnCode.Contains(filter.Search));
            if (!string.IsNullOrWhiteSpace(filter.Status)) returns = returns.Where(row => row.Status == filter.Status);
            if (filter.From.HasValue) returns = returns.Where(row => row.ReturnDate >= WarehouseTime.StartUtc(filter.From.Value));
            if (filter.To.HasValue) returns = returns.Where(row => row.ReturnDate < WarehouseTime.EndUtc(filter.To.Value));
            var rows = from row in returns
                       join warehouse in db.Warehouses on row.WarehouseId equals warehouse.WarehouseId
                       orderby row.PurchaseReturnId descending
                       select new ReturnSummary(row.PurchaseReturnId, row.ReturnCode, warehouse.WarehouseCode, row.ReturnDate, row.Status);
            page = await ListQuery.PageAsync(rows, filter, ct);
            sources = await db.ImportReceipts.Where(row => row.Status == "COMPLETED" && (admin || assigned.Contains(row.WarehouseId))
                    && (!filter.WarehouseId.HasValue || row.WarehouseId==filter.WarehouseId)
                    && (sourceCode==null || row.ImportCode.Contains(sourceCode)))
                .OrderByDescending(row => row.ImportId).Take(50).Select(row => new ReturnSource(row.ImportId, row.ImportCode)).ToListAsync(ct);
        }
        if(enabled)
        {
            var ids=page.Items.Select(x=>x.Id).ToArray();
            ViewData["ReturnWork"]=await work.Where(x=>ids.Contains(x.DocumentId)).ToArrayAsync(ct);
        }
        return View(new ReturnsListPage(kind, page.Items, sources, filter));
    }
    [HttpGet, Authorize(Policy = Access.ReturnWrite)]
    public async Task<IActionResult> Create(string kind, int sourceId, CancellationToken ct,int? trip=null)
    {
        if (!ValidKind(kind)) return NotFound();
        int? warehouseId = await SourceWarehouseAsync(kind, sourceId, ct);
        if (!warehouseId.HasValue) return NotFound();
        if (!Access.CanAccess(User, warehouseId.Value)) return Forbid();
        var form = await PopulateAsync(new ReturnForm { Kind = kind, SourceId = sourceId, WarehouseId = warehouseId.Value,Trip=trip }, ct);
        form.Lines = form.SourceLines.Select(line => new ReturnLineInput { SourceLineId = line.Id }).ToList();
        return View(form);
    }

    [HttpPost, Authorize(Policy = Access.ReturnWrite)]
    public async Task<IActionResult> Create(string kind, int sourceId, ReturnForm form, CancellationToken ct)
    {
        if (!ValidKind(kind)) return NotFound();
        int? warehouseId = await SourceWarehouseAsync(kind, sourceId, ct);
        if (!warehouseId.HasValue) return NotFound();
        if (!Access.CanAccess(User, warehouseId.Value) ||
            !int.TryParse(User.FindFirst(Access.EmployeeClaim)?.Value, out int employeeId)) return Forbid();
        form.Kind = kind;
        form.SourceId = sourceId;
        form.WarehouseId = warehouseId.Value;
        await PopulateAsync(form, ct);

        var selected = ValidateLines(form);
        var originals = form.SourceLines.ToDictionary(line => line.Id);

        if (!ModelState.IsValid)
        {
            Normalize(form);
            return View(form);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        int returnId;
        try
        {
            if (kind == "customer")
            {
                int customerId = await db.ExportReceipts.Where(row => row.ExportId == sourceId).Select(row => row.CustomerId).SingleAsync(ct);
                var header = new SalesReturn
                {
                    ReturnCode = form.Code.Trim(), ExportId = sourceId, CustomerId = customerId,
                    WarehouseId = warehouseId.Value, CreatedBy = employeeId, ReturnDate = DateTime.UtcNow, Reason = form.Reason
                };
                db.SalesReturns.Add(header);
                await db.SaveChangesAsync(ct);
                returnId = header.SalesReturnId;
                db.ReturnDetails.AddRange(selected.Select(line => new ReturnDetail
                {
                    SalesReturnId = returnId, ProductId = originals[line.SourceLineId].ProductId,
                    WarehouseId = warehouseId.Value, LocationId = line.LocationId, ExportId = sourceId,
                    ExportDetailId = line.SourceLineId, Quantity = line.Quantity, Condition = line.Condition
                }));
            }
            else
            {
                int supplierId = await db.ImportReceipts.Where(row => row.ImportId == sourceId).Select(row => row.SupplierId).SingleAsync(ct);
                var header = new PurchaseReturn
                {
                    ReturnCode = form.Code.Trim(), ImportId = sourceId, SupplierId = supplierId,
                    WarehouseId = warehouseId.Value, CreatedBy = employeeId, ReturnDate = DateTime.UtcNow, Reason = form.Reason
                };
                db.PurchaseReturns.Add(header);
                await db.SaveChangesAsync(ct);
                returnId = header.PurchaseReturnId;
                db.PurchaseReturnDetails.AddRange(selected.Select(line => new PurchaseReturnDetail
                {
                    PurchaseReturnId = returnId, ProductId = originals[line.SourceLineId].ProductId,
                    WarehouseId = warehouseId.Value, LocationId = line.LocationId, ImportId = sourceId,
                    ImportDetailId = line.SourceLineId, Quantity = line.Quantity
                }));
            }
            await db.SaveChangesAsync(ct);
            if(kind=="customer"&&form.Trip.HasValue)
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.ReturnTripSources(SalesReturnId,DeliveryId) VALUES({returnId},{form.Trip})",ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Mã trả đã tồn tại hoặc chứng từ gốc vừa thay đổi.");
            Normalize(form);
            return View(form);
        }
        return RedirectToAction(nameof(Details), new { kind, id = returnId });
    }

    [HttpGet]
    public async Task<IActionResult> Details(string kind, int id, CancellationToken ct)
    {
        if (!ValidKind(kind)) return NotFound();
        int? warehouseId = await ReturnWarehouseAsync(kind, id, ct);
        if (!warehouseId.HasValue) return NotFound();
        if (!Access.CanAccess(User, warehouseId.Value)) return Forbid();
        var details=await ReadAsync(kind,id,Guid.NewGuid(),ct);
        if(details.PostingId.HasValue)await Progress(kind,id,warehouseId.Value,ct);
        if(kind=="customer"&&details.Status=="APPROVED"&&lotReturnGate.AllowsDraft(User))
        {
            try
            {
                var preview=await customerLotDraft.PreviewAsync(User,id,ct);
                int allocationChoices=preview.Sources.Sum(source=>preview.Origins.Count(origin=>origin.ExportDetailId==source.ExportDetailId
                    &&origin.ProductId==source.ProductId&&origin.ExportedQuantity>origin.ReturnedQuantity));
                details=allocationChoices>500
                    ?details with{ShowCustomerLotDraft=true,CustomerLotDraftNotice="Phiếu có quá nhiều lựa chọn lô để nhập an toàn trên một lần lưu. Hãy nhờ quản lý xử lý phân bổ."}
                    :details with{ShowCustomerLotDraft=true,CustomerLotDraft=new CustomerReturnLotDraftPage(preview.SourceVersion,
                        preview.Revision,preview.SavedSourceVersion,preview.CurrentAllocations,preview.Sources,preview.Origins)};
            }
            catch(CustomerReturnLotValidationException error)
            {details=details with{ShowCustomerLotDraft=true,CustomerLotDraftNotice=error.Message};}
            catch(Exception error) when(error is not OperationCanceledException)
            {
                logger.LogError(error,"Customer lot-return preview failed for return {ReturnId}",id);
                details=details with{ShowCustomerLotDraft=true,CustomerLotDraftNotice="Chưa tải được phân bổ lô. Không gửi lại yêu cầu đang xử lý; hãy tải lại trang hoặc liên hệ quản lý."};
            }
        }
        if(kind=="supplier"&&details.Status=="APPROVED"&&lotReturnGate.AllowsDraft(User))
        {
            try
            {
                var preview=await supplierLotDraft.PreviewAsync(User,id,ct);
                int allocationChoices=preview.Sources.Sum(source=>preview.Origins.Count(origin=>origin.ImportDetailId==source.ImportDetailId
                    &&origin.ProductId==source.ProductId));
                details=allocationChoices>500
                    ?details with{ShowSupplierLotDraft=true,SupplierLotDraftNotice="Phiếu có quá nhiều lựa chọn lô để nhập an toàn trên một lần lưu. Hãy nhờ quản lý xử lý phân bổ."}
                    :details with{ShowSupplierLotDraft=true,SupplierLotDraft=new SupplierReturnLotDraftPage(preview.SourceVersion,
                        preview.PolicyVersion,preview.Revision,preview.SavedSourceVersion,preview.SavedPolicyVersion,preview.SavedWarehouseDate,
                        preview.WarehouseDate,preview.CurrentAllocations,preview.Sources,preview.Receipts,preview.Origins,preview.Balances,
                        preview.ProtectedHeld)};
            }
            catch(SupplierReturnLotValidationException error)
            {details=details with{ShowSupplierLotDraft=true,SupplierLotDraftNotice=error.Message};}
            catch(Exception error) when(error is not OperationCanceledException)
            {
                logger.LogError(error,"Supplier lot-return preview failed for return {ReturnId}",id);
                details=details with{ShowSupplierLotDraft=true,SupplierLotDraftNotice="Chưa tải được phân bổ lô. Hãy tải lại trang hoặc liên hệ quản lý."};
            }
        }
        return View(details);
    }

    [HttpPost, Authorize(Policy = Access.PostReturn)]
    public async Task<IActionResult> Post(string kind, int id, Guid requestId, CancellationToken ct)
    {
        if (!ValidKind(kind)) return NotFound();
        int? warehouseId = await ReturnWarehouseAsync(kind, id, ct);
        if (!warehouseId.HasValue) return NotFound();
        if (!Access.CanAccess(User, warehouseId.Value) ||
            !int.TryParse(User.FindFirst(Access.EmployeeClaim)?.Value, out int employeeId)) return Forbid();
        if (requestId == Guid.Empty) return BadRequest();
        try { await posting.PostAsync(kind == "customer" ? "SALES_RETURN" : "PURCHASE_RETURN", id, employeeId, requestId, ct); }
        catch (SqlException error) when (StockPostingService.IsUserConflict(error.Number))
        {
            ModelState.AddModelError("", StockPostingService.MessageFor(error));
            return View(nameof(Details), await ReadAsync(kind, id, requestId, ct));
        }
        TempData["Success"] = "Phiếu trả đã được ghi sổ.";
        return RedirectToAction(nameof(Details), new { kind, id });
    }

    private Task<int?> SourceWarehouseAsync(string kind, int id, CancellationToken ct) => kind == "customer"
        ? db.ExportReceipts.Where(row => row.ExportId == id && row.Status == "COMPLETED").Select(row => (int?)row.WarehouseId).SingleOrDefaultAsync(ct)
        : db.ImportReceipts.Where(row => row.ImportId == id && row.Status == "COMPLETED").Select(row => (int?)row.WarehouseId).SingleOrDefaultAsync(ct);

    private Task<int?> ReturnWarehouseAsync(string kind, int id, CancellationToken ct) => kind == "customer"
        ? db.SalesReturns.Where(row => row.SalesReturnId == id).Select(row => (int?)row.WarehouseId).SingleOrDefaultAsync(ct)
        : db.PurchaseReturns.Where(row => row.PurchaseReturnId == id).Select(row => (int?)row.WarehouseId).SingleOrDefaultAsync(ct);

    private async Task<ReturnForm> PopulateAsync(ReturnForm form, CancellationToken ct)
    {
        if (form.Kind == "customer")
        {
            form.SourceCode = await db.ExportReceipts.Where(row => row.ExportId == form.SourceId).Select(row => row.ExportCode).SingleAsync(ct);
            form.SourceLines = await (from line in db.ExportDetails
                                      join product in db.Products on line.ProductId equals product.ProductId
                                      where line.ExportId == form.SourceId
                                      orderby line.ExportDetailId
                                      select new ReturnSourceLine(line.ExportDetailId, line.ProductId, product.ProductCode + " · " + product.ProductName,
                                          (from item in db.DeliveryDetails join trip in db.Deliveries on item.DeliveryId equals trip.DeliveryId
                                           where item.ExportDetailId==line.ExportDetailId&&trip.DeliveryStatus=="DELIVERED" select item.Quantity).Sum(),
                                          (from returned in db.ReturnDetails
                                           join posted in db.StockPostings on returned.SalesReturnId equals posted.SalesReturnId
                                           where returned.ExportDetailId == line.ExportDetailId select returned.Quantity).Sum())).ToListAsync(ct);
            if(form.Trip.HasValue&&await ExchangesReady(ct))
            {
                var caps=await db.Database.SqlQuery<TripBalance>($"""
                    SELECT d.ExportDetailId,SUM(d.Quantity)-ISNULL((SELECT SUM(r.Quantity) FROM dbo.ReturnTripSources x
                       JOIN dbo.ReturnDetails r ON r.SalesReturnId=x.SalesReturnId JOIN dbo.StockPostings p ON p.SalesReturnId=x.SalesReturnId
                       WHERE x.DeliveryId={form.Trip} AND r.ExportDetailId=d.ExportDetailId),0) Remaining
                    FROM dbo.DeliveryDetails d JOIN dbo.Deliveries t ON t.DeliveryId=d.DeliveryId
                    WHERE d.DeliveryId={form.Trip} AND d.ExportId={form.SourceId} AND t.DeliveryStatus='DELIVERED'
                    GROUP BY d.ExportDetailId
                    """).ToDictionaryAsync(x=>x.ExportDetailId,x=>x.Remaining,ct);
                form.SourceLines=form.SourceLines.Where(l=>caps.ContainsKey(l.Id)).Select(l=>l with{
                    OriginalQuantity=Math.Min(caps[l.Id],l.OriginalQuantity-l.Returned),Returned=0}).ToArray();
                if(caps.Count==0)ModelState.AddModelError("","Chuyến chưa giao thành công hoặc không thuộc phiếu này.");
            }
        }
        else
        {
            form.SourceCode = await db.ImportReceipts.Where(row => row.ImportId == form.SourceId).Select(row => row.ImportCode).SingleAsync(ct);
            form.SourceLines = await (from line in db.ImportDetails
                                      join accepted in db.Set<ReceiptAllocation>() on line.ImportDetailId equals accepted.ImportDetailId
                                      join product in db.Products on line.ProductId equals product.ProductId
                                      where line.ImportId == form.SourceId
                                      orderby line.ImportDetailId
                                      select new ReturnSourceLine(line.ImportDetailId, line.ProductId, product.ProductCode + " · " + product.ProductName, accepted.BadQuantity > 0 ? accepted.BadQuantity : line.Quantity,
                                          accepted.Returned, accepted.QuarantineLocationId)).ToListAsync(ct);
        }
        form.Locations = await db.WarehouseLocations.Where(row => row.WarehouseId == form.WarehouseId && row.IsActive)
            .OrderBy(row => row.LocationCode).Select(row => new ReturnLocation(row.LocationId, row.LocationCode, row.IsQuarantine)).ToListAsync(ct);
        return form;
    }

    private sealed record TripBalance(int ExportDetailId,decimal Remaining);
    private void Normalize(ReturnForm form)
    {
        var attempted = form.Lines.ToLookup(line => line.SourceLineId);
        var sources = form.SourceLines.DistinctBy(line => line.Id).ToList();
        var display = sources.SelectMany(source => attempted[source.Id].DefaultIfEmpty(new ReturnLineInput { SourceLineId = source.Id })
            .Select(line => (Source: source, Input: line))).ToList();
        bool sameOrder = form.Lines.Select(line => line.SourceLineId).SequenceEqual(display.Select(row => row.Source.Id));
        form.SourceLines = display.Select(row => row.Source).ToList();
        form.Lines = display.Select(row => row.Input).ToList();
        if (!sameOrder)
            foreach (string key in ModelState.Keys.Where(key => key.StartsWith("Lines[", StringComparison.Ordinal)).ToArray())
                ModelState.Remove(key);
    }

    private async Task<ReturnDetailsModel> ReadAsync(string kind, int id, Guid requestId, CancellationToken ct)
    {
        string code, status;
        string? reason;
        int warehouseId, sourceId;
        long? postingId;
        List<ReturnedLine> lines;
        if (kind == "customer")
        {
            var header = await db.SalesReturns.AsNoTracking().SingleAsync(row => row.SalesReturnId == id, ct);
            code = header.ReturnCode; status = header.Status; reason = header.Reason; warehouseId = header.WarehouseId; sourceId = header.ExportId;
            postingId = await db.StockPostings.Where(row => row.SalesReturnId == id).Select(row => (long?)row.PostingId).SingleOrDefaultAsync(ct);
            lines = await (from line in db.ReturnDetails
                           join product in db.Products on line.ProductId equals product.ProductId
                           join location in db.WarehouseLocations on line.LocationId equals location.LocationId
                           where line.SalesReturnId == id orderby line.ReturnDetailId
                           select new ReturnedLine(product.ProductCode + " · " + product.ProductName, location.LocationCode, line.Quantity, line.Condition)).ToListAsync(ct);
        }
        else
        {
            var header = await db.PurchaseReturns.AsNoTracking().SingleAsync(row => row.PurchaseReturnId == id, ct);
            code = header.ReturnCode; status = header.Status; reason = header.Reason; warehouseId = header.WarehouseId; sourceId = header.ImportId;
            postingId = await db.StockPostings.Where(row => row.PurchaseReturnId == id).Select(row => (long?)row.PostingId).SingleOrDefaultAsync(ct);
            lines = await (from line in db.PurchaseReturnDetails
                           join product in db.Products on line.ProductId equals product.ProductId
                           join location in db.WarehouseLocations on line.LocationId equals location.LocationId
                           where line.PurchaseReturnId == id orderby line.PurchaseReturnDetailId
                           select new ReturnedLine(product.ProductCode + " · " + product.ProductName, location.LocationCode, line.Quantity, "")).ToListAsync(ct);
        }
        string warehouse = await db.Warehouses.Where(row => row.WarehouseId == warehouseId).Select(row => row.WarehouseName).SingleAsync(ct);
        return new ReturnDetailsModel(kind, id, code, warehouseId, warehouse, sourceId, status, reason, lines, postingId, requestId);
    }

    private List<ReturnLineInput> ValidateLines(ReturnForm form)
    {
        var selected = form.Lines.Where(line => line.Quantity != 0 || line.LocationId != 0).ToList();
        var originals = form.SourceLines.ToDictionary(line => line.Id);
        var locations = form.Locations.ToDictionary(location => location.Id);
        if (selected.Count is < 1 or > 50 ||
            selected.Any(line => !originals.TryGetValue(line.SourceLineId, out var original) ||
                line.Quantity <= 0 || !DocumentRules.IsAmount(line.Quantity) || line.Quantity > original.OriginalQuantity - original.Returned ||
                !locations.TryGetValue(line.LocationId, out var location) ||
                (original.RequiredLocationId is int quarantine && line.LocationId != quarantine) ||
                (form.Kind == "customer" && (line.Condition is not ("GOOD" or "DAMAGED") ||
                    line.Condition == "DAMAGED" && !location.IsQuarantine))))
            ModelState.AddModelError("", "Chọn đúng dòng gốc, số lượng trong phần còn được trả và vị trí cùng kho. Hàng hỏng cần ô cách ly.");

        if (selected.All(line => DocumentRules.IsAmount(line.Quantity)) &&
            selected.GroupBy(line => line.SourceLineId).Any(group => originals.TryGetValue(group.Key, out var original) &&
                group.Sum(line => line.Quantity) > original.OriginalQuantity - original.Returned))
            ModelState.AddModelError("", "Tổng lượng trả phân bổ cho cùng dòng gốc vượt phần còn được trả.");
        return selected;
    }
}




