using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed class AccountController(
    WarehouseDbContext db, IPasswordHasher<WarehouseUser> hasher, AccountAccess access) : Controller
{
    [AllowAnonymous, HttpGet]
    public IActionResult Login(string? returnUrl) =>
        User.Identity?.IsAuthenticated == true
            ? RedirectToAction("Index", "Home")
            : View(new LoginForm { ReturnUrl = returnUrl });

    [AllowAnonymous, HttpPost, EnableRateLimiting("login")]
    public async Task<IActionResult> Login(LoginForm input, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return View(input);

        string name = input.UserName.Trim();
        var account = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(user => user.UserName == name, cancellationToken);
        var validPassword = account is not null && VerifyPassword(account, input.Password);
        var principal = validPassword ? await access.PrincipalAsync(account!, cancellationToken) : null;
        if (principal is null)
        {
            ModelState.AddModelError("", "Tên đăng nhập hoặc mật khẩu không hợp lệ.");
            return View(input);
        }

        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
        if (Url.IsLocalUrl(input.ReturnUrl))
            return LocalRedirect(input.ReturnUrl);
        return RedirectToAction("Index", "Home");
    }

    [Authorize, HttpPost]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }

    [AllowAnonymous, HttpGet]
    public IActionResult Denied()
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return View();
    }

    private bool VerifyPassword(WarehouseUser account, string password)
    {
        try
        {
            return hasher.VerifyHashedPassword(account, account.PasswordHash, password)
                != PasswordVerificationResult.Failed;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
