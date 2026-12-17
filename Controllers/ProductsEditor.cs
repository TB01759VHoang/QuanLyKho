using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class ProductsController
{
    [HttpGet, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        if (id == 0 && !Access.Can(User, Access.EditListPrice)) return Forbid();
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(row => row.ProductId == id, ct);
        if (id != 0 && product is null) return NotFound();
        var form = product is null ? new ProductForm() : new ProductForm
        {
            Id = id, Code = product.ProductCode, Name = product.ProductName, CategoryId = product.CategoryId,
            UnitId = product.UnitId, ListPrice = Access.Can(User, Access.EditListPrice) ? product.ListPrice : null, Description = product.Description, MinStock = product.MinStock, IsActive = product.IsActive,
            OriginType=product.OriginType, CountryOfOrigin=product.CountryOfOrigin
        };
        return View(await PopulateAsync(form, ct));
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Edit(int id, ProductForm form, CancellationToken ct)
    {
        form.Id = id;
        bool canSetPrice = Access.Can(User, Access.EditListPrice);
        if (id == 0 && !canSetPrice) return Forbid();
        if (canSetPrice && (form.ListPrice is not decimal price || price <= 0 || !DocumentRules.IsAmount(price)))
            ModelState.AddModelError(nameof(form.ListPrice), "Nhập giá niêm yết là số nguyên lớn hơn 0.");
        if (form.OriginType=="IMPORTED" && string.IsNullOrWhiteSpace(form.CountryOfOrigin))
            ModelState.AddModelError(nameof(form.CountryOfOrigin),"Nhập nước sản xuất cho hàng nhập khẩu.");
        if (!await db.Categories.AnyAsync(row => row.CategoryId == form.CategoryId, ct))
            ModelState.AddModelError(nameof(form.CategoryId), "Chọn danh mục đã có.");
        if (!await db.Units.AnyAsync(row => row.UnitId == form.UnitId, ct))
            ModelState.AddModelError(nameof(form.UnitId), "Chọn đơn vị cơ sở đã có.");
        if (!DocumentRules.IsAmount(form.MinStock))
            ModelState.AddModelError(nameof(form.MinStock), "Tồn tối thiểu phải là số nguyên không âm.");
        if (!ModelState.IsValid) return View(await PopulateAsync(form, ct));

        var product = id == 0 ? new Product() : await db.Products.SingleOrDefaultAsync(row => row.ProductId == id, ct);
        if (product is null) return NotFound();
        if(!Access.Can(User,Access.ApprovePurchase)&&form.MinStock!=product.MinStock)
            return Forbid();
        if(id!=0&&product.UnitId!=form.UnitId&&!canSetPrice)return Forbid();
        if (id != 0 && product.UnitId != form.UnitId &&
            ((!canSetPrice && product.ListPrice.HasValue) || await db.Set<ProductUnitConversion>().AnyAsync(row => row.ProductId == id, ct)
             || await db.ImportDetails.AnyAsync(row => row.ProductId == id, ct) ||
             await db.PurchaseOrderDetails.AnyAsync(row => row.ProductId == id, ct) ||
             await db.SalesOrderDetails.AnyAsync(row => row.ProductId == id, ct) ||
             await db.Stock.AnyAsync(row => row.ProductId == id, ct)))
        {
            ModelState.AddModelError(nameof(form.UnitId), "Kiểm tra chứng từ, tồn kho, quy đổi sẵn có và quyền giá trước khi đổi đơn vị cơ sở.");
            return View(await PopulateAsync(form, ct));
        }

        product.ProductCode = form.Code.Trim();
        product.ProductName = form.Name.Trim();
        product.CategoryId = form.CategoryId;
        product.UnitId = form.UnitId;
        product.Description = form.Description?.Trim();
        var oldMinimum=product.MinStock;
        product.MinStock = form.MinStock;
        if (canSetPrice) product.ListPrice = form.ListPrice;
        product.IsActive = form.IsActive;
        product.OriginType=form.OriginType;
        product.CountryOfOrigin=form.CountryOfOrigin?.Trim();
        if (id == 0) db.Products.Add(product);
        try
        {
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            await db.SaveChangesAsync(ct);
            if(oldMinimum!=product.MinStock)
            {
                int actor=int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
                    VALUES({actor},'PRODUCT_MINIMUM','Products',{product.ProductId.ToString()},{oldMinimum+" → "+product.MinStock},SYSUTCDATETIME())
                    """,ct);
            }
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 51121 })
        {
            ModelState.AddModelError(nameof(form.IsActive), "SKU còn hàng đã giữ. Xử lý cam kết trước khi ngừng hoạt động.");
            return View(await PopulateAsync(form, ct));
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            ModelState.AddModelError(nameof(form.Code), "Mã SKU đã tồn tại hoặc danh mục đã thay đổi.");
            return View(await PopulateAsync(form, ct));
        }
        return RedirectToAction(nameof(Index), new { search = product.ProductCode });
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var product = await db.Products.SingleOrDefaultAsync(row => row.ProductId == id, ct);
        if (product is null) return NotFound();
        db.Products.Remove(product);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            TempData["Error"] = "Sản phẩm đã được tham chiếu. Có thể sửa và chọn ngừng hoạt động.";
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> AddBarcode(int id, string? barcode, CancellationToken ct)
    {
        if (!await db.Products.AnyAsync(row => row.ProductId == id, ct)) return NotFound();
        if (string.IsNullOrWhiteSpace(barcode) || barcode.Length > 60 || barcode.Any(ch => ch < 33 || ch > 126))
            TempData["Error"] = "Mã vạch cần từ 1 đến 60 ký tự ASCII, không có khoảng trắng.";
        else
        {
            db.ProductBarcodes.Add(new ProductBarcode { ProductId = id, Barcode = barcode });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException error) when (DocumentRules.IsConflict(error)) { TempData["Error"] = "Mã vạch đã tồn tại."; }
        }
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> DeleteBarcode(int id, int barcodeId, CancellationToken ct)
    {
        await db.ProductBarcodes.Where(row => row.ProductId == id && row.ProductBarcodeId == barcodeId).ExecuteDeleteAsync(ct);
        return RedirectToAction(nameof(Edit), new { id });
    }

    private async Task<ProductForm> PopulateAsync(ProductForm form, CancellationToken ct)
    {
        form.Categories = await db.Categories.OrderBy(row => row.CategoryName)
            .Select(row => new SelectListItem(row.CategoryName, row.CategoryId.ToString())).ToListAsync(ct);
        form.Units = await db.Units.OrderBy(row => row.UnitName)
            .Select(row => new SelectListItem(row.UnitName, row.UnitId.ToString())).ToListAsync(ct);
        form.Barcodes = await db.ProductBarcodes.AsNoTracking().Where(row => row.ProductId == form.Id).ToListAsync(ct);
        return form;
    }
}


