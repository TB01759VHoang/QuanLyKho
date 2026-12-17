using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

bool createAdmin = args.Contains("--create-admin", StringComparer.Ordinal);
var builder = WebApplication.CreateBuilder(args.Where(arg => arg != "--create-admin").ToArray());
string connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Thiếu cấu hình ConnectionStrings__DefaultConnection.");

DeploymentChecks.Configure(builder, connectionString);
builder.Services.AddDbContext<WarehouseDbContext>(options => options.UseSqlServer(connectionString));
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    options.Filters.AddService<AutoCodeFilter>();
    options.ModelMetadataDetailsProviders.Add(new WholeNumberMetadata());
    options.ModelValidatorProviders.Add(new WholeNumberValidatorProvider());
});
builder.Services.AddScoped<AccountAccess>();
builder.Services.AddScoped<DemoQuickLoginGate>();
builder.Services.AddScoped<DemoAccountDirectory>();
builder.Services.AddScoped<DepartmentRequestService>();
builder.Services.AddScoped<WorkDesk>();
builder.Services.AddScoped<DepartmentRequestGate>();
builder.Services.AddScoped<CountShortageWorkflow>();
builder.Services.AddScoped<CountShortageGate>();
builder.Services.AddScoped<StockPostingService>();
builder.Services.AddTransferLotReceiveHttp();
builder.Services.AddTransferLotSourceHttp();
builder.Services.AddCustomerReturnLotHttp();
builder.Services.AddScoped<DocumentLotHttpGate>();
builder.Services.AddScoped<LotReceiptDraftService>();
builder.Services.AddScoped<LotExportDraftService>();
builder.Services.AddScoped<LotCountDraftService>();
builder.Services.AddScoped<CodeGenerator>();
builder.Services.AddScoped<AutoCodeFilter>();
builder.Services.AddScoped<IPasswordHasher<WarehouseUser>, PasswordHasher<WarehouseUser>>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/Denied";
    options.Cookie.Name = "QuanLyKho.Session";
    if (!builder.Environment.IsDevelopment()) options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.EventsType = typeof(AccountAccess);
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = false;
});
builder.Services.AddAuthorization(options =>
{
    foreach (string permission in new[]
    {
        Access.RefundCreate, Access.RefundConfirm, Access.RefundHigh, Access.SupplySuggest,
        Access.Audit, Access.Drive, Access.DepartmentRead, Access.DepartmentCreate, Access.DepartmentApprove, Access.DepartmentWarehouseApprove, Access.DepartmentIssue,
        Access.EditListPrice, Access.CreateSalesCustomer, Access.SalesPrices, Access.SalesStock, Access.ViewPrices, Access.CatalogRead, Access.WarehouseRead, Access.ManageCatalog, Access.PurchaseRead,
        Access.PurchaseWrite, Access.ApprovePurchase, Access.Receive, Access.Inspect, Access.PostImport, Access.SalesRead, Access.SalesWrite,
        Access.ApproveSales, Access.Export, Access.PostExport, Access.Deliver,
        Access.Transfer, Access.PostTransfer, Access.ReturnWrite, Access.PostReturn, Access.Count, Access.ApproveCount, Access.PostCount
    })
        options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser()
            .RequireAssertion(context => Access.Can(context.User, permission)));
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        int seconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retry)
            ? Math.Max(1, (int)Math.Ceiling(retry.TotalSeconds)) : 60;
        context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
        if (context.HttpContext.Request.Path.StartsWithSegments("/DepartmentRequests"))
        {
            await context.HttpContext.Response.WriteAsync("Vui lòng chờ trước khi kiểm tra hàng lần tiếp theo.", cancellationToken);
            return;
        }
        await context.HttpContext.Response.WriteAsync($"Bạn đã thử đăng nhập quá nhiều lần. Vui lòng chờ {seconds} giây rồi thử lại.", cancellationToken);
    };
    options.AddPolicy("availability", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) }));
    options.AddPolicy("login", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();
if (app.Environment.IsProduction())
{
    var health = app.Services.GetRequiredService<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService>();
    if ((await health.CheckHealthAsync()).Status != Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy)
        throw new InvalidOperationException("Chưa đủ điều kiện chạy Production. Kiểm tra kết nối, lược đồ và cờ tính năng.");
}
if (createAdmin)
{
    await BootstrapAdmin.CreateAsync(app.Services);
    return;
}

if (!string.IsNullOrWhiteSpace(app.Configuration["Deployment:TrustedProxy"])) app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = _ => false
}).AllowAnonymous();
app.MapHealthChecks("/health/ready").AllowAnonymous();
app.MapStaticAssets();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}").WithStaticAssets();
app.Run();

public partial class Program { }




