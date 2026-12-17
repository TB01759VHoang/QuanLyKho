using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class WarehousesController
{
    [HttpGet, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        if (id == 0 && !User.IsInRole(Access.Admin) || id != 0 && !Access.CanAccess(User, id)) return Forbid();
        var row = await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(row => row.WarehouseId == id, ct);
        if (id != 0 && row is null) return NotFound();
        return View(row is null ? new WarehouseForm() : new WarehouseForm
        {
            Id = id, Code = row.WarehouseCode, Name = row.WarehouseName, Address = row.Address, Phone = row.Phone, IsActive = row.IsActive
        });
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Edit(int id, WarehouseForm form, CancellationToken ct)
    {
        if (id == 0 && !User.IsInRole(Access.Admin) || id != 0 && !Access.CanAccess(User, id)) return Forbid();
        form.Id = id;
        if (!ModelState.IsValid) return View(form);
        var row = id == 0 ? new Warehouse() : await db.Warehouses.SingleOrDefaultAsync(row => row.WarehouseId == id, ct);
        if (row is null) return NotFound();
        row.WarehouseCode = form.Code.Trim();
        row.WarehouseName = form.Name.Trim();
        row.Address = form.Address;
        row.Phone = form.Phone;
        row.IsActive = form.IsActive;
        if (id == 0) db.Warehouses.Add(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (error.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 51121 })
        {
            ModelState.AddModelError(nameof(form.IsActive), "Kho còn hàng đã giữ. Xử lý cam kết trước khi ngừng hoạt động.");
            return View(form);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            ModelState.AddModelError(nameof(form.Code), "Mã kho đã tồn tại.");
            return View(form);
        }
        return RedirectToAction(nameof(Details), new { id = row.WarehouseId });
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        if (!Access.CanAccess(User, id)) return Forbid();
        try { await db.Warehouses.Where(row => row.WarehouseId == id).ExecuteDeleteAsync(ct); }
        catch (SqlException error) when (error.Number == 547) { TempData["Error"] = "Kho đã có vị trí, phân công hoặc chứng từ. Có thể chọn ngừng hoạt động."; }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Area(int id, int areaId, string? name, CancellationToken ct)
    {
        if (!Access.CanAccess(User, id)) return Forbid();
        if (!await db.Warehouses.AnyAsync(row => row.WarehouseId == id, ct)) return NotFound();
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80) TempData["Error"] = "Tên khu cần từ 1 đến 80 ký tự.";
        else
        {
            var row = areaId == 0 ? new WarehouseArea { WarehouseId = id }
                : await db.WarehouseAreas.SingleOrDefaultAsync(row => row.AreaId == areaId && row.WarehouseId == id, ct);
            if (row is null) return NotFound();
            row.AreaName = name.Trim();
            if (areaId == 0) db.WarehouseAreas.Add(row);
            await SavePlaceAsync(ct);
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Shelf(int id, int shelfId, int areaId, string? code, CancellationToken ct)
    {
        if (!Access.CanAccess(User, id)) return Forbid();
        if (!await db.WarehouseAreas.AnyAsync(row => row.AreaId == areaId && row.WarehouseId == id, ct))
            TempData["Error"] = "Khu phải thuộc đúng kho.";
        else if (!ValidCode(code, 30)) TempData["Error"] = "Mã kệ cần từ 1 đến 30 ký tự ASCII không có khoảng trắng.";
        else
        {
            var row = shelfId == 0 ? new WarehouseShelf { WarehouseId = id, AreaId = areaId }
                : await db.WarehouseShelves.SingleOrDefaultAsync(row => row.ShelfId == shelfId && row.WarehouseId == id && row.AreaId == areaId, ct);
            if (row is null) return NotFound();
            row.ShelfCode = code!;
            if (shelfId == 0) db.WarehouseShelves.Add(row);
            await SavePlaceAsync(ct);
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpGet, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Location(int warehouseId, int id, CancellationToken ct)
    {
        if (!Access.CanAccess(User, warehouseId)) return Forbid();
        var row = await db.WarehouseLocations.AsNoTracking().SingleOrDefaultAsync(row => row.LocationId == id && row.WarehouseId == warehouseId, ct);
        if (id != 0 && row is null) return NotFound();
        var form = row is null ? new LocationForm { WarehouseId = warehouseId } : new LocationForm
        {
            Id = id, WarehouseId = warehouseId, ShelfId = row.ShelfId, Code = row.LocationCode,
            IsActive = row.IsActive, IsQuarantine = row.IsQuarantine
        };
        return View(await LocationChoicesAsync(form, ct));
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Location(int warehouseId, int id, LocationForm form, CancellationToken ct)
    {
        if (!Access.CanAccess(User, warehouseId)) return Forbid();
        form.Id = id;
        form.WarehouseId = warehouseId;
        if (!await db.WarehouseShelves.AnyAsync(row => row.ShelfId == form.ShelfId && row.WarehouseId == warehouseId, ct))
            ModelState.AddModelError(nameof(form.ShelfId), "Kệ phải thuộc đúng kho.");
        if (!ModelState.IsValid) return View(await LocationChoicesAsync(form, ct));

        var row = id == 0 ? new WarehouseLocation { WarehouseId = warehouseId }
            : await db.WarehouseLocations.SingleOrDefaultAsync(row => row.LocationId == id && row.WarehouseId == warehouseId, ct);
        if (row is null) return NotFound();
        if (id != 0 && (row.ShelfId != form.ShelfId || row.IsQuarantine != form.IsQuarantine) &&
            (await db.Stock.AnyAsync(stock => stock.LocationId == id, ct) ||
             await db.ImportDetails.AnyAsync(line => line.LocationId == id, ct) ||
             await db.ExportDetails.AnyAsync(line => line.LocationId == id, ct)))
        {
            ModelState.AddModelError("", "Ô đã có tồn hoặc chứng từ. Giữ kệ và loại ô để bảo toàn vị trí lịch sử.");
            return View(await LocationChoicesAsync(form, ct));
        }
        row.ShelfId = form.ShelfId;
        row.LocationCode = form.Code.Trim();
        row.IsActive = form.IsActive;
        row.IsQuarantine = form.IsQuarantine;
        if (id == 0) db.WarehouseLocations.Add(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (error.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 51121 })
        {
            ModelState.AddModelError(nameof(form.IsActive), "Thay đổi ô sẽ thiếu hàng đã giữ. Xử lý cam kết trước.");
            return View(await LocationChoicesAsync(form, ct));
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            ModelState.AddModelError(nameof(form.Code), "Mã ô đã tồn tại trong kệ hoặc kệ không còn hợp lệ.");
            return View(await LocationChoicesAsync(form, ct));
        }
        return RedirectToAction(nameof(Details), new { id = warehouseId });
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> DeletePlace(int id, string kind, int placeId, CancellationToken ct)
    {
        if (!Access.CanAccess(User, id)) return Forbid();
        try
        {
            switch (kind)
            {
                case "area": await db.WarehouseAreas.Where(row => row.AreaId == placeId && row.WarehouseId == id).ExecuteDeleteAsync(ct); break;
                case "shelf": await db.WarehouseShelves.Where(row => row.ShelfId == placeId && row.WarehouseId == id).ExecuteDeleteAsync(ct); break;
                case "location": await db.WarehouseLocations.Where(row => row.LocationId == placeId && row.WarehouseId == id).ExecuteDeleteAsync(ct); break;
                default: return BadRequest();
            }
        }
        catch (SqlException error) when (error.Number == 547) { TempData["Error"] = "Vị trí đã có dữ liệu liên quan và chưa thể xóa."; }
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task<LocationForm> LocationChoicesAsync(LocationForm form, CancellationToken ct)
    {
        form.Shelves = await (from shelf in db.WarehouseShelves
                             join area in db.WarehouseAreas on shelf.AreaId equals area.AreaId
                             where shelf.WarehouseId == form.WarehouseId
                             orderby area.AreaName, shelf.ShelfCode
                             select new SelectListItem(area.AreaName + " / " + shelf.ShelfCode, shelf.ShelfId.ToString())).ToListAsync(ct);
        return form;
    }

    private static bool ValidCode(string? code, int max) =>
        !string.IsNullOrWhiteSpace(code) && code.Length <= max && code.All(ch => ch is >= (char)33 and <= (char)126);

    private async Task SavePlaceAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error)) { TempData["Error"] = "Tên hoặc mã đã tồn tại trong vị trí cha."; }
    }
}
