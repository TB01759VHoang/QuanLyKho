using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace QuanLyKho.Data;

public static class DeploymentChecks
{
    public static void Configure(WebApplicationBuilder builder, string connection)
    {
        var configuration = builder.Configuration;
        if (builder.Environment.IsProduction())
        {
            var name = new SqlConnectionStringBuilder(connection).InitialCatalog;
            if (string.IsNullOrWhiteSpace(name) || name.Contains("Integration", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Demo", StringComparison.OrdinalIgnoreCase) || configuration.GetValue<bool>("DemoQuickLogin:Enabled"))
                throw new InvalidOperationException("Production cần cơ sở dữ liệu riêng và phải tắt đăng nhập nhanh.");
        }

        if (configuration["Deployment:TrustedProxy"] is { Length: > 0 } address)
        {
            var proxy = IPAddress.Parse(address);
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
                options.KnownProxies.Add(proxy);
                options.ForwardLimit = 1;
            });
        }

        builder.Services.AddHealthChecks().AddCheck<WarehouseReadiness>("warehouse", timeout: TimeSpan.FromSeconds(6));
    }
}

public sealed class WarehouseReadiness(IConfiguration config, IWebHostEnvironment environment) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var db = new SqlConnection(config.GetConnectionString("DefaultConnection"));
        await db.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            SELECT CASE WHEN OBJECT_ID('dbo.Stock','U') IS NULL OR OBJECT_ID('dbo.StockPostings','U') IS NULL
                OR OBJECT_ID('dbo.SalesAvailability','V') IS NULL
                OR (@department=1 AND OBJECT_ID('dbo.PostDepartmentIssue','P') IS NULL)
                OR (@production=1 AND @department=1 AND OBJECT_ID('dbo.DepartmentHandoffs','U') IS NULL)
                OR (@shortage=1 AND OBJECT_ID('dbo.AssertCountShortageReady','P') IS NULL)
                OR (@production=1 AND (
                    OBJECT_ID('dbo.ConfirmedPurchaseBalance','V') IS NULL
                    OR OBJECT_ID('dbo.PostDepartmentBatchItem','P') IS NULL
                    OR OBJECT_ID('dbo.DepartmentProtectedBatches','V') IS NULL
                    OR COL_LENGTH('dbo.Deliveries','Revision') IS NULL
                    OR OBJECT_ID('dbo.ProtectedBinQuantities','V') IS NULL
                    OR OBJECT_ID('dbo.ReceiptPriority','V') IS NULL
                    OR OBJECT_ID('dbo.DepartmentOwners','V') IS NULL
                    OR OBJECT_ID('dbo.SalesDecisions','U') IS NULL
                    OR OBJECT_ID('dbo.DriverTrips','U') IS NULL
                    OR OBJECT_ID('dbo.RequestPerformance','V') IS NULL
                    OR OBJECT_ID('dbo.ReferenceValues','V') IS NULL
                    OR OBJECT_ID('dbo.StockBands','V') IS NULL
                    OR OBJECT_ID('dbo.ReceiptActions','U') IS NULL
                    OR OBJECT_ID('dbo.DepartmentReaders','U') IS NULL
                    OR OBJECT_ID('dbo.ReceiptPhotos','U') IS NULL
                    OR OBJECT_ID('dbo.ReviewerWork','V') IS NULL
                    OR OBJECT_ID('dbo.SourceRisks','V') IS NULL
                    OR OBJECT_ID('dbo.BookClosings','U') IS NULL
                    OR OBJECT_ID('dbo.ActiveDestinations','V') IS NULL
                    OR OBJECT_ID('dbo.TR_Posting_SourceLimit','TR') IS NULL
                    OR OBJECT_ID('dbo.TR_Stock_ProtectPicks','TR') IS NULL
                    OR OBJECT_ID('dbo.TR_StockPostings_CountCoverage','TR') IS NULL
                    OR EXISTS(SELECT 1 FROM sys.triggers WHERE is_disabled=1 AND name IN
                         ('TR_Stock_ProtectPicks','TR_Posting_SourceLimit','TR_DepartmentIssues_ProtectPicks','TR_Delivery_EndDriver','TR_StockPostings_CountSnapshot','TR_StockPostings_CountCoverage'))
                ))
                OR (@production=1 AND EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='QLK.UpgradeRun'))
                THEN 0 ELSE 1 END
            """, db) { CommandTimeout = 4 };
        command.Parameters.AddWithValue("@department", config.GetValue<bool>("DepartmentRequests:Enabled"));
        command.Parameters.AddWithValue("@shortage", config.GetValue<bool>("CountShortages:Enabled"));
        command.Parameters.AddWithValue("@production", environment.IsProduction());
        return await command.ExecuteScalarAsync(cancellationToken) is 1
            ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
    }
}
