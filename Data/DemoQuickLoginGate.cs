using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Data.SqlClient;

namespace QuanLyKho.Data;

// Passwordless account switching is an explicitly enabled, local QA tool.
public sealed class DemoQuickLoginGate(IConfiguration configuration, IWebHostEnvironment environment) : IAsyncResourceFilter
{
    public bool Allows(HttpContext context)
    {
        if (!environment.IsDevelopment() || !configuration.GetValue<bool>("DemoQuickLogin:Enabled")) return false;
        var remote = context.Connection.RemoteIpAddress;
        if (remote is null || !IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote)) return false;
        string host = context.Request.Host.Host.Trim('[', ']');
        if (!host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
            !(IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address))) return false;

        try
        {
            string catalog = new SqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection") ?? "").InitialCatalog;
            return catalog.StartsWith("QuanLyKho_Integration_", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
    }

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (!Allows(context.HttpContext)) { context.Result = new NotFoundResult(); return; }
        await next();
    }
}
