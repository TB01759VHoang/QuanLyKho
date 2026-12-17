using QuanLyKho.Models;

namespace QuanLyKho.Data;

public static class WarehouseLotClock
{
    public static DateOnly LocalDate(DateTimeOffset instant, WarehouseLotPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if(policy.WarehouseId<=0 || !policy.PolicyApproved || string.IsNullOrWhiteSpace(policy.PolicyEvidence)
            || policy.PolicyEvidence.Length>500 || string.IsNullOrWhiteSpace(policy.WindowsTimeZoneId)
            || policy.WindowsTimeZoneId.Length>128 || policy.WindowsTimeZoneId!=policy.WindowsTimeZoneId.Trim())
            throw new ArgumentException("Cần chính sách hạn và múi giờ của kho đã được xác nhận, có bằng chứng.",nameof(policy));
        // Convert an instant, never an ambiguous wall-clock DateTime at DST transitions.
        var zone=TimeZoneInfo.FindSystemTimeZoneById(policy.WindowsTimeZoneId);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant,zone).DateTime);
    }

    public static bool IsEligible(DateOnly? expiry, DateOnly warehouseDate, bool expiryRequired, bool expiryDayInclusive)
        => expiry is DateOnly day ? day>warehouseDate || (expiryDayInclusive && day==warehouseDate) : !expiryRequired;
}
