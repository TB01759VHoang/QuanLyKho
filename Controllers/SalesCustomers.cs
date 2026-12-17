using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class SalesController
{
    [HttpPost, Authorize(Policy = Access.SalesWrite), Authorize(Policy = Access.CreateSalesCustomer)]
    public async Task<IActionResult> CreateCustomer(
        CustomerContactForm input, int warehouseId, [FromServices] CodeGenerator codes, CancellationToken ct)
    {
        if (!Access.CanAccess(User, warehouseId)) return Forbid();
        if (!await db.Warehouses.AnyAsync(row => row.WarehouseId == warehouseId && row.IsActive, ct))
            return BadRequest(new { message = "Chọn kho xuất đang hoạt động." });
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var customer = new Customer
        {
            CustomerCode = await codes.NextAsync("CUSTOMER", ct),
            CustomerName = input.Name.Trim(),
            Phone = input.Phone?.Trim(),
            Email = input.Email?.Trim(),
            IsActive = true
        };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Customers.Add(customer);
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details)
            VALUES({CurrentUserId},'CUSTOMER_CREATE_SALES','Customers',{customer.CustomerId.ToString()},
                   N'Tạo khách hàng từ biểu mẫu đơn bán.')
            """, ct);
        await transaction.CommitAsync(ct);

        return Json(new { id = customer.CustomerId, code = customer.CustomerCode, name = customer.CustomerName });
    }
}

