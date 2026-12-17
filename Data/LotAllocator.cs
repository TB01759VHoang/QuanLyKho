using QuanLyKho.Models;

namespace QuanLyKho.Data;

/// <summary>Deterministic picking rules; no writes and no implicit server-local clock.</summary>
public static class LotAllocator
{
    public static LotPickPlan Plan(IEnumerable<LotCandidate> source, int warehouseId, int productId,
        decimal requested, DateOnly warehouseDate, bool expiryRequired, decimal heldByOtherOrders = 0, bool expiryDayInclusive = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (warehouseId <= 0 || productId <= 0) throw new ArgumentOutOfRangeException(nameof(warehouseId));
        if (!Amount(requested) || requested == 0) throw new ArgumentOutOfRangeException(nameof(requested));
        if (heldByOtherOrders<0 || heldByOtherOrders>99999999999999999999999999.99m
            || decimal.Round(heldByOtherOrders,2)!=heldByOtherOrders) throw new ArgumentOutOfRangeException(nameof(heldByOtherOrders));
        var candidates = source.Where(x => x.WarehouseId == warehouseId && x.ProductId == productId).ToArray();
        if (candidates.Any(x => x.LotId <= 0 || x.LocationId <= 0 || !Amount(x.Available)))
            throw new ArgumentException("Invalid lot identity or base quantity.", nameof(source));
        if (candidates.GroupBy(x => (x.LotId, x.LocationId)).Any(g => g.Count() > 1))
            throw new ArgumentException("Duplicate lot/location balance.", nameof(source));

        var eligible = candidates.Where(x => x.IsActive && x.IsVerified && !x.IsQuarantine
            && x.Available > 0 && WarehouseLotClock.IsEligible(x.ExpiryDate,warehouseDate,expiryRequired,expiryDayInclusive)).ToArray();
        decimal total = eligible.Sum(x => x.Available);
        if (requested > total - heldByOtherOrders)
            throw new InvalidOperationException("Insufficient eligible stock after other sales reservations.");

        // Expiry-required SKUs use FEFO, other SKUs FIFO. Expired lots are excluded in both.
        var ordered = expiryRequired
            ? eligible.OrderBy(x => x.ExpiryDate).ThenBy(x => x.ReceivedAt).ThenBy(x => x.LotId).ThenBy(x => x.LocationId)
            : eligible.OrderBy(x => x.ReceivedAt).ThenBy(x => x.LotId).ThenBy(x => x.LocationId);
        var picks = new List<LotPick>();
        decimal remaining = requested;
        foreach (var lot in ordered)
        {
            decimal take = Math.Min(remaining, lot.Available);
            picks.Add(new LotPick(lot.LotId, warehouseId, lot.LocationId, productId, take));
            remaining -= take;
            if (remaining == 0) break;
        }
        return new LotPickPlan(total, heldByOtherOrders, requested, picks.AsReadOnly());
    }

    private static bool Amount(decimal value) => value >= 0 && value <= 9999999999999999.99m
        && decimal.Round(value, 2) == value;
}
