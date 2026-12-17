using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class ImportsController
{
    [HttpGet, Authorize(Policy = Access.Receive)]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var receipt = await db.ImportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ImportId == id, ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId)) return Forbid();
        if (receipt.Status != "CHECKING" || !receipt.PurchaseOrderId.HasValue) return Conflict();
        var order = await db.PurchaseOrders.AsNoTracking().SingleAsync(row => row.PurchaseOrderId == receipt.PurchaseOrderId, ct);
        var lines = await db.ImportDetails.AsNoTracking().Where(row => row.ImportId == id).OrderBy(row => row.ImportDetailId).ToListAsync(ct);
        var input = await PopulateAsync(new CreateImportForm
        {
            EditId = id, Code = receipt.ImportCode, Version = DraftVersion.For(receipt, lines)
        }, order, ct);
        input.Lines = lines.Select(line => new ImportLineInput
        {
            OrderDetailId = line.OrderDetailId ?? 0, LocationId = line.LocationId,
            Quantity = OrderUnits.DisplayQuantity(line.Quantity, input.OrderLines.FirstOrDefault(source => source.Id == line.OrderDetailId)?.ReceivingFactor)
        }).ToList();
        NormalizeLines(input);
        return View("Create", input);
    }

    [HttpPost, Authorize(Policy = Access.Receive)]
    public async Task<IActionResult> Edit(int id, CreateImportForm input, CancellationToken ct)
    {
        input.EditId = id;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var receipt = await db.ImportReceipts.FromSqlInterpolated($"SELECT * FROM dbo.ImportReceipts WITH (UPDLOCK,HOLDLOCK) WHERE ImportId={id}").SingleOrDefaultAsync(ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId)) return Forbid();
        if (receipt.Status != "CHECKING" || !receipt.PurchaseOrderId.HasValue) return Conflict();
        var order = await db.PurchaseOrders.AsNoTracking().SingleAsync(row => row.PurchaseOrderId == receipt.PurchaseOrderId, ct);
        await PopulateAsync(input, order, ct);
        var requested = ValidateLines(input);
        var lines = await db.ImportDetails.AsNoTracking().Where(row => row.ImportId == id).OrderBy(row => row.ImportDetailId).ToListAsync(ct);
        if (DraftVersion.For(receipt, lines) != input.Version)
            ModelState.AddModelError("", "Phiếu đã được sửa ở phiên khác. Mở lại trước khi thay đổi.");
        if (!ModelState.IsValid)
        {
            await transaction.RollbackAsync(ct);
            NormalizeLines(input);
            return View("Create", input);
        }
        var sourceSummaries = input.OrderLines.ToDictionary(line => line.Id);
        var originalLines = await db.PurchaseOrderDetails.Where(row => row.PurchaseOrderId == order.PurchaseOrderId).ToDictionaryAsync(row => row.OrderDetailId, ct);
        try
        {
            await db.ImportCheckDetails.Where(row => row.ImportId == id).ExecuteDeleteAsync(ct);
            await db.ImportChecks.Where(row => row.ImportId == id).ExecuteDeleteAsync(ct);
            await db.ImportDetails.Where(row => row.ImportId == id).ExecuteDeleteAsync(ct);
            receipt.ImportCode = input.Code.Trim();
            db.ImportDetails.AddRange(requested.Select(line => new ImportDetail
            {
                ImportId = id, PurchaseOrderId = order.PurchaseOrderId, OrderDetailId = line.OrderDetailId,
                WarehouseId = receipt.WarehouseId, LocationId = line.LocationId,
                ProductId = originalLines[line.OrderDetailId].ProductId, Quantity = OrderUnits.BaseQuantity(line.Quantity, sourceSummaries[line.OrderDetailId].ReceivingFactor),
                UnitCost = originalLines[line.OrderDetailId].UnitPrice
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Mã phiếu đã tồn tại hoặc có dữ liệu liên quan đang được sử dụng.");
            NormalizeLines(input);
            return View("Create", input);
        }
        TempData["Success"] = "Đã sửa phiếu. Cần kiểm hàng lại trước khi chốt.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Policy = Access.Receive)]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var receipt = await db.ImportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ImportId == id, ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId)) return Forbid();
        int changed = await db.ImportReceipts.Where(row => row.ImportId == id && (row.Status == "NEW" || row.Status == "CHECKING"))
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, "CANCELLED"), ct);
        if (changed == 0) return Conflict();
        return RedirectToAction(nameof(Details), new { id });
    }
}

