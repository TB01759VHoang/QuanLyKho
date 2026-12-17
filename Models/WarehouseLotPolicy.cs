namespace QuanLyKho.Models;

/// <summary>Loaded from approved warehouse policy; no machine-local/default timezone.</summary>
public sealed record WarehouseLotPolicy(int WarehouseId, string WindowsTimeZoneId,
    bool ExpiryDayInclusive, bool OpeningCohortFifoAllowed, bool PolicyApproved, string? PolicyEvidence);
