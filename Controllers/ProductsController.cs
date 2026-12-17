using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.CatalogRead)]
public sealed partial class ProductsController(WarehouseDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Details(int id,CancellationToken ct)
    {
        bool prices=Access.Can(User,Access.SalesPrices)||Access.Can(User,Access.EditListPrice);
        var item=await (from p in db.Products.AsNoTracking()
                        join u in db.Units on p.UnitId equals u.UnitId
                        join c in db.Categories on p.CategoryId equals c.CategoryId
                        where p.ProductId==id
                        select new { Row=new ProductRow(p.ProductId,p.ProductCode,p.ProductName,c.CategoryName,
                            u.UnitName,p.IsActive,p.OriginType,p.CountryOfOrigin,prices?p.ListPrice:null),p.Description })
                        .SingleOrDefaultAsync(ct);
        if(item==null)return NotFound();
        ViewData["Description"]=item.Description;
        if(Access.Can(User,Access.WarehouseRead)&&await StockBand.Installed(db,ct))
        {
            var allowed=Access.AssignedWarehouses(User);
            bool admin=User.IsInRole(Access.Admin);
            ViewData["Warehouses"]=await db.Warehouses.Where(w=>w.IsActive&&(admin||allowed.Contains(w.WarehouseId)))
                .ToDictionaryAsync(w=>w.WarehouseId,w=>w.WarehouseName,ct);
            ViewData["Bands"]=await StockBand.Query(db).Where(b=>b.ProductId==id&&(admin||allowed.Contains(b.WarehouseId)))
                .OrderBy(b=>b.WarehouseId).ToArrayAsync(ct);
        }
        return View(item.Row);
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search, int page = 1, CancellationToken cancellationToken = default, string? origin=null)
    {
        const int pageSize = 20;
        search = search?.Trim();
        if (search?.Length > 150)
            search = search[..150];

        var products = db.Products.AsNoTracking();
        if(origin is "DOMESTIC" or "IMPORTED" or "UNKNOWN") products=products.Where(p=>p.OriginType==origin);
        else origin=null;
        if (!string.IsNullOrWhiteSpace(search))
            products = products.Where(product => product.ProductCode.Contains(search) || product.ProductName.Contains(search) || db.ProductBarcodes.Any(barcode => barcode.ProductId == product.ProductId && barcode.Barcode == search));

        bool viewSalePrice = Access.Can(User, Access.SalesPrices) || Access.Can(User, Access.EditListPrice);
        var rows = from product in products
                   join category in db.Categories on product.CategoryId equals category.CategoryId
                   join unit in db.Units on product.UnitId equals unit.UnitId
                   orderby product.ProductCode, product.ProductId
                   select new ProductRow(product.ProductId, product.ProductCode, product.ProductName,
                       category.CategoryName, unit.UnitName, product.IsActive,product.OriginType,product.CountryOfOrigin, viewSalePrice ? product.ListPrice : null);

        int total = await rows.CountAsync(cancellationToken);
        int pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        page = Math.Clamp(page, 1, pages);
        var items = await rows.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return View(new ProductList(search, page, pages, total, items,origin));
    }
}


