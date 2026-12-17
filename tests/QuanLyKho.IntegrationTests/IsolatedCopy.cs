using Microsoft.Data.SqlClient;

namespace QuanLyKho.IntegrationTests;

internal static class IsolatedCopy
{
    // Verify the catalog twice. A copied connection string or a renamed demo must not receive fixtures.
    internal static async Task RequireAsync(string connection, bool lots=false)
    {
        string prefix = lots ? "QuanLyKho_Integration_Lots_Upgrade_" : "QuanLyKho_Integration_Upgrade_";
        var target = new SqlConnectionStringBuilder(connection).InitialCatalog;
        if (!target.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(target[prefix.Length..], "N", out var run))
            throw new InvalidOperationException("Expected a fresh database from New-UpgradeQa.ps1. No SQL sent.");
        await using var db = new SqlConnection(connection);
        await db.OpenAsync();
        await using var command = new SqlCommand("""
            SELECT CONVERT(nvarchar(32),value) FROM sys.extended_properties
            WHERE class=0 AND name=N'QLK.UpgradeRun' AND DB_NAME()=@target
            """, db);
        command.Parameters.AddWithValue("@target", target);
        if (await command.ExecuteScalarAsync() as string != run.ToString("N"))
            throw new InvalidOperationException("QA marker mismatch. No fixture writes.");
    }
}
