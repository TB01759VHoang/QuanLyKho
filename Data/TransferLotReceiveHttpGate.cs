using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace QuanLyKho.Data;

/// <summary>Off by default. No connection is opened to decide whether this isolated HTTP experiment is available.</summary>
public sealed partial class TransferLotReceiveHttpGate(WarehouseDbContext db, IConfiguration configuration) : IAsyncResourceFilter
{
    public const string ConfigurationKey = "LotIntegration:EnableTransferReceiveHttp";
    [GeneratedRegex("\\AQuanLyKho_Integration_Lots_[A-Za-z0-9_]{1,100}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex IsolatedCatalog();

    public bool IsEnabled => bool.TryParse(configuration[ConfigurationKey], out bool enabled) && enabled && IsolatedCatalog().IsMatch(db.Database.GetDbConnection().Database);
    public bool Allows(System.Security.Claims.ClaimsPrincipal user) => IsEnabled && HasClaims(user);
    private static bool HasClaims(System.Security.Claims.ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true && Access.Can(user, Access.WarehouseRead)
        && (Access.Can(user, Access.Receive) || Access.Can(user, Access.PostTransfer))
        && int.TryParse(user.FindFirst(Access.EmployeeClaim)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int employee) && employee > 0;

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (!IsEnabled)
        { context.Result = new NotFoundResult(); return; }
        var user = context.HttpContext.User;
        if (!HasClaims(user))
        { context.Result = new ForbidResult(); return; }
        await next();
    }
}
