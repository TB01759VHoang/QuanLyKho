namespace QuanLyKho.Models;

/// <summary>Base-unit balance snapshot. Proposals do not reserve it; protected sales holds are supplied separately.</summary>
public sealed record LotCandidate(int LotId, int WarehouseId, int LocationId, int ProductId,
    decimal Available, DateOnly? ExpiryDate, DateTimeOffset ReceivedAt,
    bool IsVerified = true, bool IsQuarantine = false, bool IsActive = true);

public sealed record LotPick(int LotId, int WarehouseId, int LocationId, int ProductId, decimal Quantity);

/// <summary>A proposal only. The posting transaction must revalidate stock and eligibility.</summary>
public sealed record LotPickPlan(decimal Eligible, decimal HeldByOtherOrders, decimal Requested,
    IReadOnlyList<LotPick> Picks);
