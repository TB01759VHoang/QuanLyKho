using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.WarehouseRead)]
public sealed partial class WarehousesController(WarehouseDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(ListFilter filter, CancellationToken cancellationToken)
    {
        var warehouseIds = User.FindAll(Access.WarehouseClaim).Select(claim => int.Parse(claim.Value)).ToArray();
        var warehouses = db.Warehouses.AsNoTracking();
        if (!User.IsInRole(Access.Admin))
            warehouses = warehouses.Where(warehouse => warehouseIds.Contains(warehouse.WarehouseId));

        if (filter.WarehouseId.HasValue && !Access.CanAccess(User, filter.WarehouseId.Value)) return Forbid();
        filter.Search = filter.Search?.Trim();
        if (!string.IsNullOrWhiteSpace(filter.Search))
            warehouses = warehouses.Where(row => row.WarehouseCode.Contains(filter.Search) || row.WarehouseName.Contains(filter.Search));
        return View(await ListQuery.PageAsync(warehouses.OrderBy(row => row.WarehouseCode), filter, cancellationToken));
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id, CancellationToken cancellationToken)
    {
        if (!Access.CanAccess(User, id))
            return Forbid();

        var warehouse = await db.Warehouses.AsNoTracking()
            .SingleOrDefaultAsync(warehouse => warehouse.WarehouseId == id, cancellationToken);
        if (warehouse is null) return NotFound();
        var areas = await db.WarehouseAreas.AsNoTracking().Where(row => row.WarehouseId == id)
            .OrderBy(row => row.AreaName).ToListAsync(cancellationToken);
        var shelves = await db.WarehouseShelves.AsNoTracking().Where(row => row.WarehouseId == id)
            .OrderBy(row => row.ShelfCode).ToListAsync(cancellationToken);
        var locations = await (from location in db.WarehouseLocations
                               join shelf in db.WarehouseShelves on location.ShelfId equals shelf.ShelfId
                               join area in db.WarehouseAreas on shelf.AreaId equals area.AreaId
                               where location.WarehouseId == id
                               orderby area.AreaName, shelf.ShelfCode, location.LocationCode
                               select new LocationRow(location.LocationId, location.LocationCode, area.AreaName,
                                   shelf.ShelfCode, location.IsQuarantine, location.IsActive)).ToListAsync(cancellationToken);
        return View(new WarehouseDetails(warehouse, areas, shelves, locations));
    }
}


