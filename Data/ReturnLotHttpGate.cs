using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace QuanLyKho.Data;

/// <summary>Disabled unless explicitly enabled on an isolated lot-integration database.</summary>
public sealed partial class ReturnLotHttpGate(WarehouseDbContext db,IConfiguration configuration):IAsyncResourceFilter
{
    public const string ConfigurationKey="LotIntegration:EnableReturnLotDraftHttp";

    [GeneratedRegex("\\AQuanLyKho_Integration_Lots_[A-Za-z0-9_]{1,100}\\z",RegexOptions.CultureInvariant)]
    private static partial Regex IsolatedCatalog();

    public bool IsEnabled=>bool.TryParse(configuration[ConfigurationKey],out bool enabled)&&enabled
        &&IsolatedCatalog().IsMatch(db.Database.GetDbConnection().Database);

    public bool AllowsDraft(ClaimsPrincipal user)=>IsEnabled&&HasClaims(user);

    private static bool HasClaims(ClaimsPrincipal user)=>user.Identity?.IsAuthenticated==true
        &&Access.Can(user,Access.WarehouseRead)&&Access.Can(user,Access.ReturnWrite)
        &&int.TryParse(user.FindFirst(Access.EmployeeClaim)?.Value,NumberStyles.None,CultureInfo.InvariantCulture,out int employee)&&employee>0;

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context,ResourceExecutionDelegate next)
    {
        if(!IsEnabled){context.Result=new NotFoundResult();return;}
        if(!HasClaims(context.HttpContext.User)){context.Result=new ForbidResult();return;}
        await next();
    }
}
