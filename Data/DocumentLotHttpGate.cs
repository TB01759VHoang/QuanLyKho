using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace QuanLyKho.Data;

public sealed partial class DocumentLotHttpGate(WarehouseDbContext db,IConfiguration configuration):IAsyncResourceFilter
{
    public const string ConfigurationKey="LotIntegration:EnableDocumentLotHttp";
    [GeneratedRegex(@"\AQuanLyKho_Integration_Lots_[A-Za-z0-9_]{1,100}\z",RegexOptions.CultureInvariant)]
    private static partial Regex Catalog();
    public bool IsEnabled=>bool.TryParse(configuration[ConfigurationKey],out bool value)&&value&&Catalog().IsMatch(db.Database.GetDbConnection().Database);
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context,ResourceExecutionDelegate next)
    {
        if(!IsEnabled){context.Result=new NotFoundResult();return;}
        if(context.HttpContext.User.Identity?.IsAuthenticated!=true
            ||!int.TryParse(context.HttpContext.User.FindFirst(Access.EmployeeClaim)?.Value,NumberStyles.None,CultureInfo.InvariantCulture,out int employee)||employee<=0)
        {context.Result=new ForbidResult();return;}
        await next();
    }
}
