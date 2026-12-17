using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace QuanLyKho.Controllers;
[Authorize]
public sealed class HelpController : Controller
{
    [HttpGet]
    public IActionResult Index() => View();
}
