using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace QuanLyKho.Controllers;

public sealed partial class OperationsController
{
    [HttpPost]
    public async Task<IActionResult> MultiUnit(bool enabled, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        int userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.OperationalOptions SET MultiUnitEnabled={enabled},
                UpdatedByUserId={userId}, UpdatedAt=SYSUTCDATETIME() WHERE Id=1
            """, ct);
        TempData["Success"] = enabled ? "Đã bật đa đơn vị tính." : "Dòng chứng từ mới dùng đơn vị cơ sở.";
        return RedirectToAction(nameof(Index));
    }
}

