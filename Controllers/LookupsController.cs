using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.ManageCatalog)]
public sealed class LookupsController(WarehouseDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(ListFilter filter, string kind = "categories", CancellationToken ct = default)
    {
        if (kind is not ("categories" or "units")) return NotFound();
        filter.Search = filter.Search?.Trim();
        var rows = kind == "categories"
            ? db.Categories.Where(row => filter.Search == null || filter.Search == "" || row.CategoryName.Contains(filter.Search))
                .OrderBy(row => row.CategoryName).Select(row => new LookupRow(row.CategoryId, row.CategoryName))
            : db.Units.Where(row => filter.Search == null || filter.Search == "" || row.UnitName.Contains(filter.Search))
                .OrderBy(row => row.UnitName).Select(row => new LookupRow(row.UnitId, row.UnitName));
        var page = await ListQuery.PageAsync(rows, filter, ct);
        return View(new LookupList(kind, page.Items, filter));
    }
    [HttpPost]
    public async Task<IActionResult> Save(string kind, int id, string? name, CancellationToken ct)
    {
        if (kind is not ("categories" or "units")) return NotFound();
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > (kind == "categories" ? 100 : 40))
        {
            TempData["Error"] = "Nhập tên hợp lệ trong độ dài cho phép.";
            return RedirectToAction(nameof(Index), new { kind });
        }
        if (kind == "categories")
        {
            var row = id == 0 ? new Category() : await db.Categories.SingleOrDefaultAsync(row => row.CategoryId == id, ct);
            if (row is null) return NotFound();
            row.CategoryName = name.Trim();
            if (id == 0) db.Categories.Add(row);
        }
        else
        {
            var row = id == 0 ? new Unit() : await db.Units.SingleOrDefaultAsync(row => row.UnitId == id, ct);
            if (row is null) return NotFound();
            var normalized = name.Trim().ToLowerInvariant() switch
            {
                "gram" or "gam" or "g" => "g",
                "kilogram" or "kilôgam" or "kg" => "kg",
                "ram" or "ram giấy" => "Ram",
                _ => name.Trim()
            };
            if(id!=0 && !string.Equals(row.UnitName, normalized, StringComparison.OrdinalIgnoreCase)
                && (await db.Products.AnyAsync(p=>p.UnitId==id,ct) || await db.Set<ProductUnitConversion>().AnyAsync(u=>u.UnitId==id,ct)))
            {
                TempData["Error"]="Đơn vị đã dùng cho sản phẩm hoặc quy đổi. Hãy tạo đơn vị mới để giữ nguyên dữ liệu cũ.";
                return RedirectToAction(nameof(Index),new{kind});
            }
            row.UnitName = normalized;
            if (id == 0) db.Units.Add(row);
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error)) { TempData["Error"] = "Tên đã tồn tại."; }
        return RedirectToAction(nameof(Index), new { kind });
    }

    [HttpPost]
    public async Task<IActionResult> Delete(string kind, int id, CancellationToken ct)
    {
        if (kind is not ("categories" or "units")) return NotFound();
        try
        {
            if (kind == "categories") await db.Categories.Where(row => row.CategoryId == id).ExecuteDeleteAsync(ct);
            else await db.Units.Where(row => row.UnitId == id).ExecuteDeleteAsync(ct);
        }
        catch (Microsoft.Data.SqlClient.SqlException error) when (error.Number == 547) { TempData["Error"] = "Danh mục đang được sử dụng."; }
        return RedirectToAction(nameof(Index), new { kind });
    }
}

