using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class ExportsController
{
    [HttpGet, Authorize(Policy = Access.Export)]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var receipt = await db.ExportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ExportId == id, ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId)) return Forbid();
        if (receipt.Status != "APPROVED" || !receipt.SalesOrderId.HasValue) return Conflict();
        var order = await db.SalesOrders.AsNoTracking().SingleAsync(row => row.SalesOrderId == receipt.SalesOrderId, ct);
        var lines = await db.ExportDetails.AsNoTracking().Where(row => row.ExportId == id).OrderBy(row => row.ExportDetailId).ToListAsync(ct);
        var input = await PopulateAsync(new CreateExportForm
        {
            EditId = id, Code = receipt.ExportCode, Version = DraftVersion.For(receipt, lines)
        }, order, ct);
        input.Lines = lines.Select(line => new ExportLineInput
        {
            SalesOrderDetailId = line.SalesOrderDetailId ?? 0, LocationId = line.LocationId,
            Quantity = OrderUnits.DisplayQuantity(line.Quantity, input.OrderLines.FirstOrDefault(source => source.Id == line.SalesOrderDetailId)?.UnitFactor)
        }).ToList();
        Normalize(input);
        return View("Create", input);
    }

    [HttpPost, Authorize(Policy = Access.Export)]
    public async Task<IActionResult> Edit(int id, CreateExportForm input, CancellationToken ct)
    {
        input.EditId = id;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await LockDraftAsync(id, "Transaction", ct))
            return Conflict("Phiếu xuất đang được cập nhật. Hãy mở lại phiếu.");
        var receipt = await db.ExportReceipts.FromSqlInterpolated($"SELECT * FROM dbo.ExportReceipts WITH (UPDLOCK,HOLDLOCK) WHERE ExportId={id}").SingleOrDefaultAsync(ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId)) return Forbid();
        if (receipt.Status != "APPROVED" || !receipt.SalesOrderId.HasValue) return Conflict();
        var order = await db.SalesOrders.AsNoTracking().SingleAsync(row => row.SalesOrderId == receipt.SalesOrderId, ct);
        await PopulateAsync(input, order, ct);
        var requested = ValidateLines(input);
        var lines = await db.ExportDetails.AsNoTracking().Where(row => row.ExportId == id).OrderBy(row => row.ExportDetailId).ToListAsync(ct);
        if (DraftVersion.For(receipt, lines) != input.Version)
            ModelState.AddModelError("", "Phiếu đã được sửa ở phiên khác. Mở lại trước khi thay đổi.");
        if (!ModelState.IsValid)
        {
            await transaction.RollbackAsync(ct);
            Normalize(input);
            return View("Create", input);
        }
        var originalLines = await db.SalesOrderDetails.Where(row => row.SalesOrderId == order.SalesOrderId).ToDictionaryAsync(row => row.SalesOrderDetailId, ct);
        try
        {
            await db.ExportDetails.Where(row => row.ExportId == id).ExecuteDeleteAsync(ct);
            receipt.ExportCode = input.Code.Trim();
            db.ExportDetails.AddRange(requested.Select(line => new ExportDetail
            {
                ExportId = id, SalesOrderId = order.SalesOrderId, SalesOrderDetailId = line.SalesOrderDetailId,
                WarehouseId = receipt.WarehouseId, LocationId = line.LocationId,
                ProductId = originalLines[line.SalesOrderDetailId].ProductId, Quantity = OrderUnits.BaseQuantity(line.Quantity, originalLines[line.SalesOrderDetailId].UnitFactor)
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError("", "Mã phiếu đã tồn tại hoặc dòng phiếu đang được sử dụng.");
            Normalize(input);
            return View("Create", input);
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    private static string DraftLockResource(int id) => $"QLK.ExportDraft/{id}";

    private async Task<bool> LockDraftAsync(int id, string owner, CancellationToken ct)
    {
        var result = await db.Database.SqlQuery<int>($"""
            DECLARE @result int;
            EXEC @result=sys.sp_getapplock @Resource={DraftLockResource(id)},
                @LockMode=N'Exclusive', @LockOwner={owner}, @LockTimeout=5000;
            SELECT @result AS Value;
            """).ToListAsync(ct);
        return result.Single() >= 0;
    }

    [HttpPost, Authorize(Policy = Access.Export)]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var receipt = await db.ExportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ExportId == id, ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId)) return Forbid();
        int changed = await db.ExportReceipts.Where(row => row.ExportId == id && (row.Status == "NEW" || row.Status == "APPROVED"))
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, "CANCELLED"), ct);
        if (changed == 0) return Conflict();
        return RedirectToAction(nameof(Details), new { id });
    }
}

