using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.WarehouseRead)]
public sealed partial class TransfersController(WarehouseDbContext db, StockPostingService posting) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(ListFilter filter, CancellationToken ct)
    {
        if (filter.WarehouseId.HasValue && !Access.CanAccess(User, filter.WarehouseId.Value)) return Forbid();
        await ListQuery.PrepareAsync(db, User, filter, ["NEW", "APPROVED", "IN_TRANSIT", "COMPLETED", "CANCELLED"], ct);
        var transfers = db.StockTransfers.AsNoTracking();
        if (!User.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(User);
            transfers = transfers.Where(row => assigned.Contains(row.FromWarehouseId) || assigned.Contains(row.ToWarehouseId));
        }
        if (filter.WarehouseId.HasValue) transfers = transfers.Where(row => (row.FromWarehouseId == filter.WarehouseId || row.ToWarehouseId == filter.WarehouseId));
        if (!string.IsNullOrWhiteSpace(filter.Status)) transfers = transfers.Where(row => row.Status == filter.Status);
        if (!string.IsNullOrWhiteSpace(filter.Search)) transfers = transfers.Where(row => row.TransferCode.Contains(filter.Search));
        if (filter.From.HasValue) transfers = transfers.Where(row => row.TransferDate >= WarehouseTime.StartUtc(filter.From.Value));
        if (filter.To.HasValue) transfers = transfers.Where(row => row.TransferDate < WarehouseTime.EndUtc(filter.To.Value));
        var rows = from transfer in transfers
                   join source in db.Warehouses on transfer.FromWarehouseId equals source.WarehouseId
                   join destination in db.Warehouses on transfer.ToWarehouseId equals destination.WarehouseId
                   orderby transfer.TransferId descending
                   select new TransferSummary(transfer.TransferId, transfer.TransferCode, source.WarehouseCode, destination.WarehouseCode, transfer.Status,
                       db.StockPostings.Where(p=>p.TransferId==transfer.TransferId && p.IsTransferDispatch).Select(p=>(DateTime?)p.PostedAt).FirstOrDefault(),
                       db.Set<TransferLineProgress>().Where(line => line.TransferId == transfer.TransferId).Sum(line => line.Pending));
        var page=await ListQuery.PageAsync(rows,filter,ct);
        if(await DispatchLog.Ready(db,ct)){
            var ids=page.Items.Select(x=>x.Id).ToArray();
            ViewData["Due"]=await db.Database.SqlQueryRaw<DispatchRow>("SELECT * FROM dbo.DispatchQueue")
                .Where(d=>d.Kind=="transfer"&&ids.Contains(d.DocumentId)).ToDictionaryAsync(d=>d.DocumentId,d=>d.DueAt,ct);
        }
        return View(page);
    }

    [HttpGet, Authorize(Policy = Access.Transfer)]
    public async Task<IActionResult> Create(int fromWarehouseId, int toWarehouseId, CancellationToken ct)
    {
        if (fromWarehouseId > 0 && !Access.CanAccess(User, fromWarehouseId) ||
            toWarehouseId > 0 && !Access.CanAccess(User, toWarehouseId)) return Forbid();
        return View(await PopulateAsync(new TransferForm
        {
            FromWarehouseId = fromWarehouseId, ToWarehouseId = toWarehouseId, Lines = [new()]
        }, ct));
    }

    [HttpPost, Authorize(Policy = Access.Transfer)]
    public async Task<IActionResult> Create(TransferForm form, CancellationToken ct)
    {
        if (!Access.CanAccess(User, form.FromWarehouseId) || !Access.CanAccess(User, form.ToWarehouseId) ||
            !int.TryParse(User.FindFirst(Access.EmployeeClaim)?.Value, out int employeeId)) return Forbid();
        await PopulateAsync(form, ct);
        ValidateLines(form);
        var stock = form.Stock.ToDictionary(row => row.StockId);
        if (!ModelState.IsValid) return View(form);

        var transfer = new StockTransfer
        {
            TransferCode = form.Code.Trim(), FromWarehouseId = form.FromWarehouseId,
            ToWarehouseId = form.ToWarehouseId, CreatedBy = employeeId, TransferDate = DateTime.UtcNow
        };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            db.StockTransfers.Add(transfer);
            await db.SaveChangesAsync(ct);
            db.StockTransferDetails.AddRange(form.Lines.Select(line => new StockTransferDetail
            {
                TransferId = transfer.TransferId, FromWarehouseId = transfer.FromWarehouseId, ToWarehouseId = transfer.ToWarehouseId,
                ProductId = stock[line.StockId].ProductId, FromLocationId = stock[line.StockId].LocationId,
                ToLocationId = line.ToLocationId, Quantity = line.Quantity
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Mã chuyển đã tồn tại hoặc vị trí đã thay đổi.");
            return View(form);
        }
        return RedirectToAction(nameof(Details), new { id = transfer.TransferId });
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var transfer = await db.StockTransfers.AsNoTracking().SingleOrDefaultAsync(row => row.TransferId == id, ct);
        if (transfer is null) return NotFound();
        if (!Access.CanAccess(User, transfer.FromWarehouseId) && !Access.CanAccess(User, transfer.ToWarehouseId)) return Forbid();
        return View(await ReadAsync(transfer, Guid.NewGuid(), ct));
    }

    [HttpPost]
    public async Task<IActionResult> Post(int id, Guid requestId, CancellationToken ct)
    {
        var transfer = await db.StockTransfers.AsNoTracking().SingleOrDefaultAsync(row => row.TransferId == id, ct);
        if (transfer is null) return NotFound();
        bool interWarehouse = transfer.FromWarehouseId != transfer.ToWarehouseId;
        if (!Access.CanAccess(User, transfer.FromWarehouseId) ||
            !(Access.Can(User, Access.PostTransfer) || interWarehouse && Access.Can(User, Access.Export)) ||
            !int.TryParse(User.FindFirst(Access.EmployeeClaim)?.Value, out int employeeId)) return Forbid();
        if (requestId == Guid.Empty) return BadRequest();
        try
        {
            if (interWarehouse) await posting.ShipTransferAsync(id, employeeId, transfer.FromWarehouseId, requestId, ct);
            else await posting.PostAsync("TRANSFER", id, employeeId, requestId, ct);
        }
        catch (SqlException error) when (StockPostingService.IsUserConflict(error.Number))
        {
            return await MovementErrorAsync(transfer, requestId, StockPostingService.MessageFor(error), ct);
        }
        TempData["Success"] = interWarehouse ? "Đã xác nhận xuất kho nguồn." : "Đã ghi sổ chuyển vị trí.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Receive(int id, TransferReceiveForm form, CancellationToken ct)
    {
        var transfer = await db.StockTransfers.AsNoTracking().SingleOrDefaultAsync(row => row.TransferId == id, ct);
        if (transfer is null) return NotFound();
        if (!Access.CanAccess(User, transfer.ToWarehouseId) ||
            !(Access.Can(User, Access.PostTransfer) || Access.Can(User, Access.Receive)) ||
            !int.TryParse(User.FindFirst(Access.EmployeeClaim)?.Value, out int employeeId)) return Forbid();
        if (form.RequestId == Guid.Empty) return BadRequest();
        if (form.Lines.Any(line => line.LostQuantity > 0) && (!CanAccess(transfer) || !Access.Can(User, Access.PostTransfer)))
            return Forbid();
        if (!ModelState.IsValid || form.Lines.Count is < 1 or > 50 ||
            form.Lines.Any(line => !DocumentRules.IsAmount(line.Quantity) || !DocumentRules.IsAmount(line.LostQuantity)))
            return await MovementErrorAsync(transfer, form.RequestId, "Kiểm tra số lượng và ghi chú.", ct);

        if(form.Lines.Any(l=>l.LostQuantity>0)&&string.IsNullOrWhiteSpace(form.Note))
            return await MovementErrorAsync(transfer,form.RequestId,"Ghi biên bản xác nhận thất lạc trước khi chốt.",ct);
        var selected = form.Lines.Where(line => line.Quantity > 0 || line.LostQuantity > 0);
        try
        {
            await posting.ReceiveTransferAsync(id, employeeId, transfer.ToWarehouseId, form.RequestId, JsonSerializer.Serialize(selected), form.Note, ct);
        }
        catch (SqlException error) when (StockPostingService.IsUserConflict(error.Number))
        {
            return await MovementErrorAsync(transfer, form.RequestId, StockPostingService.MessageFor(error), ct);
        }
        TempData["Success"] = "Đã ghi nhận đợt nhận chuyển kho.";
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task<IActionResult> MovementErrorAsync(StockTransfer transfer, Guid requestId, string message, CancellationToken ct)
    {
        ModelState.AddModelError("", message);
        var latest = await db.StockTransfers.AsNoTracking().SingleAsync(row => row.TransferId == transfer.TransferId, ct);
        return View(nameof(Details), await ReadAsync(latest, requestId, ct));
    }

    private bool CanAccess(StockTransfer transfer) =>
        Access.CanAccess(User, transfer.FromWarehouseId) && Access.CanAccess(User, transfer.ToWarehouseId);

    private async Task<TransferForm> PopulateAsync(TransferForm form, CancellationToken ct)
    {
        var warehouses = db.Warehouses.Where(row => row.IsActive);
        if (!User.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(User);
            warehouses = warehouses.Where(row => assigned.Contains(row.WarehouseId));
        }
        form.Warehouses = await warehouses.OrderBy(row => row.WarehouseCode)
            .Select(row => new SelectListItem(row.WarehouseCode + " · " + row.WarehouseName, row.WarehouseId.ToString())).ToListAsync(ct);
        form.Stock = await (from stock in db.Stock
                            join location in db.WarehouseLocations on stock.LocationId equals location.LocationId
                            join product in db.Products on stock.ProductId equals product.ProductId
                            where stock.WarehouseId == form.FromWarehouseId && stock.Quantity > 0 && location.IsActive && product.IsActive
                                && (form.FromWarehouseId == form.ToWarehouseId || !location.IsQuarantine)
                            orderby product.ProductCode, location.LocationCode
                            select new TransferStockChoice(stock.StockId, stock.LocationId, stock.ProductId,
                                product.ProductCode + " / " + location.LocationCode, stock.Quantity)).ToListAsync(ct);
        form.Destinations = await db.WarehouseLocations.Where(row => row.WarehouseId == form.ToWarehouseId && row.IsActive
            && (form.FromWarehouseId == form.ToWarehouseId || !row.IsQuarantine))
            .OrderBy(row => row.LocationCode).Select(row => new SelectListItem(row.LocationCode, row.LocationId.ToString())).ToListAsync(ct);
        return form;
    }

    private async Task<TransferDetails> ReadAsync(StockTransfer transfer, Guid requestId, CancellationToken ct)
    {
        await LoadRoutes(transfer,ct);
        string from = await db.Warehouses.Where(row => row.WarehouseId == transfer.FromWarehouseId).Select(row => row.WarehouseName).SingleAsync(ct);
        string to = await db.Warehouses.Where(row => row.WarehouseId == transfer.ToWarehouseId).Select(row => row.WarehouseName).SingleAsync(ct);
        var lines = await (from line in db.StockTransferDetails
                           join product in db.Products on line.ProductId equals product.ProductId
                           join source in db.WarehouseLocations on line.FromLocationId equals source.LocationId
                           join destination in db.WarehouseLocations on line.ToLocationId equals destination.LocationId
                           join progress in db.Set<TransferLineProgress>() on line.TransferDetailId equals progress.TransferDetailId
                           where line.TransferId == transfer.TransferId
                           orderby line.TransferDetailId
                           select new TransferLineSummary(line.TransferDetailId, product.ProductCode + " · " + product.ProductName,
                               source.LocationCode, destination.LocationCode, line.Quantity, progress.Received, progress.Pending, progress.Lost)).ToListAsync(ct);
        var dispatch = await db.StockPostings.Where(row => row.TransferId == transfer.TransferId)
            .Select(row => new { row.PostingId, row.PostedAt, row.IsTransferDispatch }).SingleOrDefaultAsync(ct);
        var receipts = await (from receipt in db.Set<TransferReceipt>()
                              join post in db.StockPostings on receipt.TransferReceiptId equals post.TransferReceiptId
                              join employee in db.Employees on post.PostedBy equals employee.EmployeeId
                              where receipt.TransferId == transfer.TransferId
                              orderby post.PostingId descending
                              select new TransferReceiptSummary(post.PostingId, employee.FullName, post.PostedAt, receipt.Note,
                                  db.Set<TransferReceiptDetail>().Where(line => line.TransferReceiptId == receipt.TransferReceiptId).Sum(line => line.Quantity),
                                  db.Set<TransferReceiptDetail>().Where(line => line.TransferReceiptId == receipt.TransferReceiptId).Sum(line => line.LostQuantity)))
            .ToListAsync(ct);
        return new TransferDetails(transfer, from, to, lines, dispatch?.PostingId, requestId,
            dispatch is { IsTransferDispatch: true } ? dispatch.PostedAt : null, receipts);
    }

    private void ValidateLines(TransferForm form)
    {
        var stock = form.Stock.ToDictionary(row => row.StockId);
        var destinations = form.Destinations.Select(row => row.Value).ToHashSet();
        if (!form.Warehouses.Any(row => row.Value == form.FromWarehouseId.ToString()) ||
            !form.Warehouses.Any(row => row.Value == form.ToWarehouseId.ToString()))
            ModelState.AddModelError("", "Chọn hai kho đang hoạt động trong phạm vi được cấp.");
        if (form.Lines.Count is < 1 or > 50 || form.Lines.Any(line => line.Quantity <= 0 || !DocumentRules.IsAmount(line.Quantity) ||
                !stock.TryGetValue(line.StockId, out var source) || line.Quantity > source.Quantity ||
                line.ToLocationId == source.LocationId || !destinations.Contains(line.ToLocationId.ToString())))
            ModelState.AddModelError("", "Dòng chuyển cần vị trí nguồn đủ tồn, vị trí đích hợp lệ và khác vị trí nguồn.");
        if (form.Lines.GroupBy(line => line.StockId).Any(group => stock.TryGetValue(group.Key, out var source) && group.Sum(line => line.Quantity) > source.Quantity))
            ModelState.AddModelError("", "Tổng lượng lấy từ cùng một ô vượt tồn hiện tại.");
    }
}


