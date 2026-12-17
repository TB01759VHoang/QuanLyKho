using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.CatalogRead)]
public sealed class PartnersController(WarehouseDbContext db) : Controller
{
    private static bool ValidKind(string kind) => kind is "suppliers" or "customers";

    [HttpGet]
    public async Task<IActionResult> Index(string kind = "suppliers", string? search = null, int page = 1, CancellationToken ct = default)
    {
        if(kind=="suppliers")return RedirectToAction("Index","Suppliers",new{search,page});
        if (!ValidKind(kind)) return NotFound();
        search = search?.Trim();
        if (search?.Length > 150) search = search[..150];
        IQueryable<PartnerRow> rows = kind == "suppliers"
            ? db.Suppliers.Select(row => new PartnerRow { Id = row.SupplierId, Code = row.SupplierCode, Name = row.SupplierName, Phone = row.Phone, IsActive = row.IsActive })
            : db.Customers.Select(row => new PartnerRow { Id = row.CustomerId, Code = row.CustomerCode, Name = row.CustomerName, Phone = row.Phone, IsActive = row.IsActive });
        if (!string.IsNullOrWhiteSpace(search))
            rows = rows.Where(row => row.Code.Contains(search) || row.Name.Contains(search));
        int pages = Math.Max(1, (int)Math.Ceiling(await rows.CountAsync(ct) / 20d));
        page = Math.Clamp(page, 1, pages);
        return View(new PartnerList(kind, kind == "suppliers" ? "Nhà cung cấp" : "Khách hàng", search, page, pages,
            await rows.OrderBy(row => row.Code).Skip((page - 1) * 20).Take(20).ToListAsync(ct)));
    }

    [HttpGet, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Edit(string kind, int id, CancellationToken ct)
    {
        if(kind=="suppliers")return RedirectToAction("Edit","Suppliers",new{id});
        if (!ValidKind(kind)) return NotFound();
        PartnerForm? form;
        if (id == 0) form = new PartnerForm();
        else if (kind == "suppliers")
            form = await db.Suppliers.Where(row => row.SupplierId == id)
                .Select(row => new PartnerForm { Id = id, Code = row.SupplierCode, Name = row.SupplierName, Phone = row.Phone, Email = row.Email, IsActive = row.IsActive }).SingleOrDefaultAsync(ct);
        else
            form = await db.Customers.Where(row => row.CustomerId == id)
                .Select(row => new PartnerForm { Id = id, Code = row.CustomerCode, Name = row.CustomerName, Phone = row.Phone, Email = row.Email, IsActive = row.IsActive }).SingleOrDefaultAsync(ct);
        if (form is null) return NotFound();
        form.Kind = kind;
        return View(form);
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Edit(string kind, int id, PartnerForm form, CancellationToken ct)
    {
        if(kind=="suppliers")return BadRequest("Sử dụng biểu mẫu nhà cung cấp mới.");
        if (!ValidKind(kind)) return NotFound();
        form.Id = id;
        form.Kind = kind;
        if (!ModelState.IsValid) return View(form);
        if (kind == "suppliers")
        {
            var supplier = id == 0 ? new Supplier() : await db.Suppliers.SingleOrDefaultAsync(row => row.SupplierId == id, ct);
            if (supplier is null) return NotFound();
            supplier.SupplierCode = form.Code.Trim();
            supplier.SupplierName = form.Name.Trim();
            supplier.Phone = form.Phone;
            supplier.Email = form.Email;
            supplier.IsActive = form.IsActive;
            if (id == 0) db.Suppliers.Add(supplier);
        }
        else
        {
            var customer = id == 0 ? new Customer() : await db.Customers.SingleOrDefaultAsync(row => row.CustomerId == id, ct);
            if (customer is null) return NotFound();
            customer.CustomerCode = form.Code.Trim();
            customer.CustomerName = form.Name.Trim();
            customer.Phone = form.Phone;
            customer.Email = form.Email;
            customer.IsActive = form.IsActive;
            if (id == 0) db.Customers.Add(customer);
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            ModelState.AddModelError(nameof(form.Code), "Mã đối tác đã tồn tại.");
            return View(form);
        }
        return RedirectToAction(nameof(Index), new { kind, search = form.Code.Trim() });
    }

    [HttpPost, Authorize(Policy = Access.ManageCatalog)]
    public async Task<IActionResult> Delete(string kind, int id, CancellationToken ct)
    {
        if(kind=="suppliers")return BadRequest("Ngừng hợp tác trong hồ sơ NCC để giữ lịch sử.");
        if (!ValidKind(kind)) return NotFound();
        try
        {
            if (kind == "suppliers") await db.Suppliers.Where(row => row.SupplierId == id).ExecuteDeleteAsync(ct);
            else await db.Customers.Where(row => row.CustomerId == id).ExecuteDeleteAsync(ct);
        }
        catch (Microsoft.Data.SqlClient.SqlException error) when (error.Number == 547)
        {
            TempData["Error"] = "Đối tác đã được tham chiếu. Có thể sửa và chọn ngừng hoạt động.";
        }
        return RedirectToAction(nameof(Index), new { kind });
    }
}


