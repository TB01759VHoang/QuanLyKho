namespace QuanLyKho.Models;

public enum LotReceiptQuantityBasis { BaseUnit, ReceivingUnit }

/// <summary>Server-owned snapshots from the receipt, approved order and latest inspection.</summary>
public sealed record LotReceiptSource(int ImportDetailId, int WarehouseId, int ProductId,
    int GoodLocationId, decimal BaseQuantity, decimal GoodBaseQuantity, decimal BadBaseQuantity,
    int? QuarantineLocationId, decimal ReceivingFactor, decimal ApprovedUnitPrice, bool ExpiryRequired);

/// <summary>Quantities use the explicitly selected basis; a factor never comes from this input.</summary>
public sealed record LotReceiptInput(int ImportDetailId, string LotCode, DateOnly? ManufactureDate,
    DateOnly? ExpiryDate, decimal GoodQuantity, decimal BadQuantity,
    LotReceiptQuantityBasis QuantityBasis = LotReceiptQuantityBasis.BaseUnit);

public sealed record LotReceiptLocation(int LocationId, int WarehouseId, bool IsQuarantine, bool IsActive = true);
public sealed record LotReceiptPolicy(int ProductId, bool ExpiryRequired);
public sealed record LotReceiptSources(int ImportCheckId, IReadOnlyList<LotReceiptSource> Lines);
public sealed record LotReceiptIdentity(int LotId, int ProductId, string LotCode,
    DateOnly? ManufactureDate, DateOnly? ExpiryDate, bool IsVerified = true);

/// <summary>Validated proposal only; it is not a posting or an inventory mutation.</summary>
public sealed record LotReceiptAllocation(int ImportDetailId, int ProductId, int? ExistingLotId,
    string LotCode, DateOnly? ManufactureDate, DateOnly? ExpiryDate,
    int GoodLocationId, int? QuarantineLocationId, decimal GoodBaseQuantity, decimal BadBaseQuantity);

public sealed record LotReceiptLinePlan(int ImportDetailId, int ProductId, decimal BaseQuantity,
    decimal ReceivingFactor, decimal ApprovedUnitPrice, IReadOnlyList<LotReceiptAllocation> Allocations);

public sealed record LotReceiptPlan(int WarehouseId, int ImportCheckId, IReadOnlyList<LotReceiptLinePlan> Lines);
