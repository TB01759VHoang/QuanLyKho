using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;

namespace QuanLyKho.Controllers;

[AllowAnonymous, ServiceFilter(typeof(DemoQuickLoginGate))]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class DemoAccountsController(WarehouseDbContext db, AccountAccess access,
    DemoAccountDirectory directory, ILogger<DemoAccountsController> logger) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        int? current = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int id) ? id : null;
        // Local test harnesses check the marker before submitting any business document.
        string? run = await db.Database.SqlQueryRaw<string>("""
            SELECT CONVERT(nvarchar(32),value) AS Value FROM sys.extended_properties
            WHERE class=0 AND name=N'QLK.UpgradeRun' AND DB_NAME()=N'QuanLyKho_Integration_Upgrade_'+CONVERT(nvarchar(32),value)
            """).SingleOrDefaultAsync(ct);
        if (Guid.TryParseExact(run, "N", out _)) Response.Headers["X-QLK-Isolated-Run"] = run;
        string? countTarget=await db.Database.SqlQueryRaw<string>("""
            SELECT DB_NAME() AS Value FROM sys.extended_properties WHERE class=0 AND name=N'QLK.CountShortageTarget'
            AND DB_NAME()=CONVERT(nvarchar(128),value) AND DB_NAME() LIKE N'QuanLyKho[_]Integration[_]CountShortage[_]%'
            """).SingleOrDefaultAsync(ct);
        if(countTarget is not null) Response.Headers["X-QLK-Count-Target"]=countTarget;
        return Json(await directory.ReadAsync(current, ct));
    }

    [HttpPost, EnableRateLimiting("login")]
    public async Task<IActionResult> Login(int userId, CancellationToken ct)
    {
        if (!ModelState.IsValid || userId <= 0) return BadRequest();
        var account = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.UserId == userId, ct);
        var principal = account is null ? null : await access.PrincipalAsync(account, ct);
        if (principal is null)
        {
            TempData["Error"] = "Tài khoản không còn hoạt động. Hãy chọn tài khoản khác.";
            return RedirectToAction("Login", "Account");
        }
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
        logger.LogInformation("Local QA quick login for account {UserId}", account!.UserId);
        return RedirectToAction("Index", "Home");
    }
}
