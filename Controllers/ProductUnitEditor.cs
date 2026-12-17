using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class ProductsController
{
    [HttpGet, Authorize(Policy = Access.ManageCatalog), Authorize(Policy = Access.EditListPrice)]
    public async Task<IActionResult> Units(int id, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(row => row.ProductId == id, ct);
        if (product is null) return NotFound();
        string basis = await db.Units.Where(row => row.UnitId == product.UnitId).Select(row => row.UnitName).SingleAsync(ct);
        var units = await db.Units.Where(row => row.UnitId != product.UnitId).OrderBy(row => row.UnitName)
            .Select(row => new SelectListItem(row.UnitName, row.UnitId.ToString())).ToListAsync(ct);
        var choices = await db.Set<ProductUnitConversion>().AsNoTracking().Where(row => row.ProductId == id)
            .OrderBy(row => row.UnitId).ToListAsync(ct);
        return View(new ProductUnitsDetails(id, product.ProductCode, product.ProductName, basis,
            product.ListPrice, await OrderUnits.IsEnabledAsync(db, ct), units, choices));
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog), Authorize(Policy = Access.EditListPrice)]
    public async Task<IActionResult> SaveUnit(int id, int unitId, decimal factor, bool canPurchase, bool canSell,
        decimal? listPrice, bool isActive, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(row => row.ProductId == id, ct);
        if (product is null) return NotFound();
        if (!await OrderUnits.IsEnabledAsync(db, ct)) return Conflict("Cần bật chế độ đa đơn vị tính.");
        if (!ModelState.IsValid || unitId == product.UnitId ||
            !await db.Units.AnyAsync(row => row.UnitId == unitId, ct) ||
            factor <= 0 || factor > 99999999.9999m || decimal.Round(factor,4) != factor ||
            (isActive && !canPurchase && !canSell) || (canSell && listPrice is null) ||
            (listPrice is decimal price && (price <= 0 || !DocumentRules.IsAmount(price) || decimal.Truncate(price)!=price)))
        {
            TempData["Error"] = "Chọn đơn vị khác đơn vị cơ sở, hệ số dương tối đa bốn chữ số lẻ và giá bán là số nguyên dương theo đồng.";
            return RedirectToAction(nameof(Units), new { id });
        }

        var options = db.Set<ProductUnitConversion>();
        var entry = await options.SingleOrDefaultAsync(row => row.ProductId == id && row.UnitId == unitId, ct);
        if (entry is null)
        {
            entry = new ProductUnitConversion { ProductId = id, UnitId = unitId };
            options.Add(entry);
        }
        entry.Factor = factor;
        entry.CanPurchase = canPurchase;
        entry.CanSell = canSell;
        entry.ListPrice = listPrice;
        entry.IsActive = isActive;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        TempData["Success"] = "Đã lưu đơn vị và hệ số.";
        return RedirectToAction(nameof(Units), new { id });
    }
}

