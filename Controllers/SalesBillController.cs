using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class ExportsController
{
    [HttpGet, Authorize(Policy = Access.SalesPrices)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Bill(int id, CancellationToken ct)
    {
        var receipt = await db.ExportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ExportId == id, ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId)) return Forbid();
        if (receipt.Status != "COMPLETED" || receipt.SalesOrderId is not int orderId ||
            !await db.StockPostings.AnyAsync(row => row.ExportId == id, ct))
            return Conflict("Phiếu tính tiền cần phiếu xuất bán đã ghi sổ.");

        var header = await (from order in db.SalesOrders
                            join customer in db.Customers on order.CustomerId equals customer.CustomerId
                            join warehouse in db.Warehouses on order.WarehouseId equals warehouse.WarehouseId
                            where order.SalesOrderId == orderId
                            select new { order.OrderCode, customer.CustomerName, warehouse.WarehouseName }).SingleAsync(ct);

        var quantities = await (from line in db.ExportDetails
                           join source in db.SalesOrderDetails on line.SalesOrderDetailId equals source.SalesOrderDetailId
                           join product in db.Products on source.ProductId equals product.ProductId
                           join unit in db.Units on product.UnitId equals unit.UnitId
                           where line.ExportId == id && source.SalesOrderId == orderId
                           group line by new { source.SalesOrderDetailId, product.ProductCode, product.ProductName, UnitName = source.UnitLabel ?? unit.UnitName, source.UnitFactor, source.UnitPrice } into sale
                           orderby sale.Key.SalesOrderDetailId
                           select new { sale.Key.ProductCode, sale.Key.ProductName, sale.Key.UnitName, sale.Key.UnitFactor,
                               Quantity = sale.Sum(line => line.Quantity), sale.Key.UnitPrice }).ToListAsync(ct);
        var lines = quantities.Select(line => new SalesBillLine(line.ProductCode, line.ProductName, line.UnitName,
            OrderUnits.DisplayQuantity(line.Quantity, line.UnitFactor), line.UnitPrice)).ToList();
        if (lines.Count == 0) return Conflict("Phiếu xuất thiếu dòng đơn bán nguồn.");

        return View(new SalesBill(id, receipt.ExportCode, header.OrderCode, header.CustomerName, header.WarehouseName, receipt.ExportDate, lines));
    }
}

