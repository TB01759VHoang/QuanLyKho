using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class PurchasesController
{
    [HttpGet, Authorize(Policy = Access.PurchaseWrite), Authorize(Policy = Access.ViewPrices)]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var order = await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(row => row.PurchaseOrderId == id, ct);
        if (order is null) return NotFound();
        if (!Access.CanAccess(User, order.WarehouseId)) return Forbid();
        if (order.Status != "NEW") return Conflict();
        var lines = await db.PurchaseOrderDetails.AsNoTracking().Where(row => row.PurchaseOrderId == id)
            .OrderBy(row => row.OrderDetailId).ToListAsync(ct);
        var form = new PurchaseOrderForm
        {
            EditId = id, Version = DraftVersion.For(order, lines), Code = order.OrderCode,
            WarehouseId = order.WarehouseId, SupplierId = order.SupplierId,
            Lines = lines.Select(line => new OrderLineInput
            {
                ProductId = line.ProductId, Quantity = OrderUnits.DisplayQuantity(line.Quantity,line.UnitFactor), UnitPrice = line.UnitPrice,
                SourceLineId = line.OrderDetailId, TransactionUnitId = line.TransactionUnitId ?? 0,
                Unit = line.TransactionUnitId is int unit ? new OrderUnitSnapshot(unit, line.UnitLabel!, line.UnitFactor!.Value) : null
            }).ToList()
        };
        return View("Create", await PopulateAsync(form, ct));
    }

    [HttpPost, Authorize(Policy = Access.PurchaseWrite), Authorize(Policy = Access.ViewPrices)]
    public async Task<IActionResult> Edit(int id, PurchaseOrderForm input, CancellationToken ct)
    {
        input.EditId = id;
        if (!Access.CanAccess(User, input.WarehouseId)) return Forbid();
        await ValidateAsync(input, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var order = await db.PurchaseOrders.FromSqlInterpolated($"SELECT * FROM dbo.PurchaseOrders WITH (UPDLOCK,HOLDLOCK) WHERE PurchaseOrderId={id}")
            .SingleOrDefaultAsync(ct);
        if (order is null) return NotFound();
        if (!Access.CanAccess(User, order.WarehouseId)) return Forbid();
        if (order.Status != "NEW") return Conflict();
        var lines = await db.PurchaseOrderDetails.AsNoTracking().Where(row => row.PurchaseOrderId == id)
            .OrderBy(row => row.OrderDetailId).ToListAsync(ct);
        if (DraftVersion.For(order, lines) != input.Version)
            ModelState.AddModelError("", "Đơn đã được sửa ở phiên khác. Mở lại để xem dữ liệu mới.");
        var units = lines.Where(line => line.TransactionUnitId.HasValue).ToDictionary(line => line.OrderDetailId,
            line => (line.ProductId,new OrderUnitSnapshot(line.TransactionUnitId!.Value,line.UnitLabel!,line.UnitFactor!.Value)));
        await OrderUnits.ValidateAsync(db, input.Lines, false, ModelState, ct, units);
        if (await db.ImportReceipts.AnyAsync(row => row.PurchaseOrderId == id, ct))
            ModelState.AddModelError("", "Đơn đã có phiếu nguồn liên quan và chưa thể thay đổi dòng.");
        if (!ModelState.IsValid)
        {
            await transaction.RollbackAsync(ct);
            return View("Create", await PopulateAsync(input, ct));
        }
        order.OrderCode = input.Code.Trim();
        order.WarehouseId = input.WarehouseId;
        order.SupplierId = input.SupplierId;
        try
        {
            await db.PurchaseOrderDetails.Where(row => row.PurchaseOrderId == id).ExecuteDeleteAsync(ct);
            db.PurchaseOrderDetails.AddRange(input.Lines.Select(line => new PurchaseOrderDetail
            {
                PurchaseOrderId = id, ProductId = line.ProductId,
                Quantity = OrderUnits.BaseQuantity(line.Quantity,line.Unit?.Factor), UnitPrice = line.UnitPrice,
                TransactionUnitId = line.Unit?.UnitId, UnitLabel = line.Unit?.Label, UnitFactor = line.Unit?.Factor
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Mã đơn đã tồn tại hoặc dòng đơn đang được tham chiếu.");
            return View("Create", await PopulateAsync(input, ct));
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Policy = Access.PurchaseWrite), Authorize(Policy = Access.ViewPrices)]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var order = await db.PurchaseOrders.FromSqlInterpolated($"SELECT * FROM dbo.PurchaseOrders WITH (UPDLOCK,HOLDLOCK) WHERE PurchaseOrderId={id}")
            .SingleOrDefaultAsync(ct);
        if (order is null) return NotFound();
        if (!Access.CanAccess(User, order.WarehouseId)) return Forbid();
        if (order.Status != "NEW") return Conflict();
        if (await db.ImportReceipts.AnyAsync(row => row.PurchaseOrderId == id, ct)) return Conflict();
        order.Status = "CANCELLED";
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return RedirectToAction(nameof(Details), new { id });
    }
}

