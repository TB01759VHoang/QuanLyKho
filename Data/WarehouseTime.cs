using System.Globalization;

namespace QuanLyKho.Data;

/// <summary>Warehouse business calendar in Vietnam. SQL datetime2 events are stored as UTC.</summary>
public static class WarehouseTime
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(7);
    public static DateTime Local(DateTime utc) => DateTime.SpecifyKind(utc.Add(Offset), DateTimeKind.Unspecified);
    public static DateOnly Day(DateTime utc) => DateOnly.FromDateTime(Local(utc));
    public static DateOnly Today => Day(DateTime.UtcNow);
    public static string Format(DateTime utc) => Local(utc).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
    public static DateTime StartUtc(DateOnly day) => day == DateOnly.MinValue ? DateTime.MinValue :
        day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).Subtract(Offset);
    public static DateTime EndUtc(DateOnly day) => day == DateOnly.MaxValue
        ? DateTime.MaxValue.Subtract(Offset).AddTicks(1) : StartUtc(day.AddDays(1));
}
