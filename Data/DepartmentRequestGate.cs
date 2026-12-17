using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace QuanLyKho.Data;

public sealed class DepartmentRequestGate(IConfiguration configuration):IAsyncResourceFilter
{
    public bool IsEnabled=>bool.TryParse(configuration["DepartmentRequests:Enabled"],out bool enabled)&&enabled;
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context,ResourceExecutionDelegate next)
    {
        if(!IsEnabled){context.Result=new NotFoundResult();return;}
        if(!int.TryParse(context.HttpContext.User.FindFirst(Access.EmployeeClaim)?.Value,out int employee)||employee<=0)
        {context.Result=new ForbidResult();return;}
        await next();
    }
}
