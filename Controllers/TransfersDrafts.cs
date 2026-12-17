using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class TransfersController
{
    [HttpGet, Authorize(Policy = Access.Transfer)]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var transfer = await db.StockTransfers.AsNoTracking().SingleOrDefaultAsync(row => row.TransferId == id, ct);
        if (transfer is null) return NotFound();
        if (!CanAccess(transfer)) return Forbid();
        if (transfer.Status != "APPROVED") return Conflict();
        var lines = await db.StockTransferDetails.AsNoTracking().Where(row => row.TransferId == id).OrderBy(row => row.TransferDetailId).ToListAsync(ct);
        var stock = await db.Stock.AsNoTracking().Where(row => row.WarehouseId == transfer.FromWarehouseId).ToListAsync(ct);
        var form = new TransferForm
        {
            EditId = id, Code = transfer.TransferCode, FromWarehouseId = transfer.FromWarehouseId, ToWarehouseId = transfer.ToWarehouseId,
            Version = DraftVersion.For(transfer, lines),
            Lines = lines.Select(line => new TransferLineInput
            {
                StockId = stock.SingleOrDefault(row => row.ProductId == line.ProductId && row.LocationId == line.FromLocationId)?.StockId ?? 0,
                ToLocationId = line.ToLocationId, Quantity = line.Quantity
            }).ToList()
        };
        return View("Create", await PopulateAsync(form, ct));
    }

    [HttpPost, Authorize(Policy = Access.Transfer)]
    public async Task<IActionResult> Edit(int id, TransferForm form, CancellationToken ct)
    {
        form.EditId = id;
        if (!Access.CanAccess(User, form.FromWarehouseId) || !Access.CanAccess(User, form.ToWarehouseId)) return Forbid();
        await PopulateAsync(form, ct);
        ValidateLines(form);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var transfer = await db.StockTransfers.FromSqlInterpolated($"SELECT * FROM dbo.StockTransfers WITH (UPDLOCK,HOLDLOCK) WHERE TransferId={id}").SingleOrDefaultAsync(ct);
        if (transfer is null) return NotFound();
        if (!CanAccess(transfer)) return Forbid();
        if (transfer.Status != "APPROVED") return Conflict();
        var lines = await db.StockTransferDetails.AsNoTracking().Where(row => row.TransferId == id).OrderBy(row => row.TransferDetailId).ToListAsync(ct);
        if (DraftVersion.For(transfer, lines) != form.Version)
            ModelState.AddModelError("", "Phiếu đã thay đổi ở phiên khác. Mở lại để chỉnh sửa.");
        if (!ModelState.IsValid)
        {
            await transaction.RollbackAsync(ct);
            return View("Create", form);
        }
        var stock = form.Stock.ToDictionary(row => row.StockId);
        try
        {
            await db.StockTransferDetails.Where(row => row.TransferId == id).ExecuteDeleteAsync(ct);
            transfer.TransferCode = form.Code.Trim();
            transfer.FromWarehouseId = form.FromWarehouseId;
            transfer.ToWarehouseId = form.ToWarehouseId;
            db.StockTransferDetails.AddRange(form.Lines.Select(line => new StockTransferDetail
            {
                TransferId = id, FromWarehouseId = form.FromWarehouseId, ToWarehouseId = form.ToWarehouseId,
                ProductId = stock[line.StockId].ProductId, FromLocationId = stock[line.StockId].LocationId,
                ToLocationId = line.ToLocationId, Quantity = line.Quantity
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Mã chuyển đã tồn tại hoặc vị trí đã thay đổi.");
            return View("Create", form);
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Policy = Access.Transfer)]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var transfer = await db.StockTransfers.AsNoTracking().SingleOrDefaultAsync(row => row.TransferId == id, ct);
        if (transfer is null) return NotFound();
        if (!CanAccess(transfer)) return Forbid();
        int changed = await db.StockTransfers.Where(row => row.TransferId == id && (row.Status == "NEW" || row.Status == "APPROVED"))
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, "CANCELLED"), ct);
        if (changed == 0) return Conflict();
        return RedirectToAction(nameof(Details), new { id });
    }
}
