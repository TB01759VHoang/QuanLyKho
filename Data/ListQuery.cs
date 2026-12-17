using System.Security.Claims;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public static class ListQuery
{
    public static async Task PrepareAsync(WarehouseDbContext db, ClaimsPrincipal user, ListFilter filter, string[] statuses, CancellationToken ct)
    {
        filter.Search = filter.Search?.Trim();
        if (filter.Search?.Length > 150) filter.Search = filter.Search[..150];
        if (filter.Status?.Length > 20) filter.Status = filter.Status[..20];
        var warehouses = db.Warehouses.AsNoTracking();
        if (!user.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(user);
            warehouses = warehouses.Where(row => assigned.Contains(row.WarehouseId));
        }
        filter.Warehouses = await warehouses.OrderBy(row => row.WarehouseCode)
            .Select(row => new SelectListItem(row.WarehouseCode + " · " + row.WarehouseName, row.WarehouseId.ToString())).ToListAsync(ct);
        filter.Statuses = statuses.Select(status => new SelectListItem(status, status)).ToList();
    }

    public static async Task<ListPage<T>> PageAsync<T>(IQueryable<T> query, ListFilter filter, CancellationToken ct)
    {
        const int size = 20;
        filter.PageCount = Math.Max(1, (int)Math.Ceiling(await query.CountAsync(ct) / (double)size));
        filter.Page = Math.Clamp(filter.Page, 1, filter.PageCount);
        return new ListPage<T>(await query.Skip((filter.Page - 1) * size).Take(size).ToListAsync(ct), filter);
    }
}
