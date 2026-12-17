using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace QuanLyKho.Data;

public sealed class CountShortageGate(CountShortageWorkflow workflow) : IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context,ResourceExecutionDelegate next)
    {
        if(!workflow.IsEnabled) { context.Result=new NotFoundResult(); return; }
        if(!int.TryParse(context.HttpContext.User.FindFirst(Access.EmployeeClaim)?.Value,out int employee)||employee<=0)
        { context.Result=new ForbidResult(); return; }
        await next();
    }
}
