namespace QuanLyKho.Models;

/// <summary>Native posted receipt and quality totals, loaded by the server.</summary>
public sealed record SupplierReturnLotReceipt(long PostingId,int ImportId,int ImportDetailId,int WarehouseId,int ProductId,
    int GoodLocationId,int? QuarantineLocationId,decimal BaseQuantity,decimal GoodQuantity,decimal BadQuantity);

/// <summary>Immutable imported lot provenance and the cumulative quantity already returned against this origin.</summary>
public sealed record SupplierReturnLotOrigin(long PostingId,int ImportId,int ImportDetailId,int WarehouseId,int ProductId,int LotId,
    int GoodLocationId,int? QuarantineLocationId,decimal GoodQuantity,decimal BadQuantity,decimal ReturnedQuantity,
    string LotCode="",DateOnly? ManufactureDate=null,DateOnly? ExpiryDate=null);

public sealed record SupplierReturnLotSource(int PurchaseReturnDetailId,int WarehouseId,int ImportId,int ImportDetailId,
    int ProductId,int LocationId,decimal Quantity);

public sealed record SupplierReturnLotInput(int PurchaseReturnDetailId,long SourcePostingId,int LotId,decimal Quantity,string ExpectedBalanceVersion);

/// <summary>Physical stock without an invented receipt timestamp for unknown warehouse age.</summary>
public sealed record SupplierReturnLotPhysical(int LotId,int WarehouseId,int LocationId,int ProductId,decimal Available,DateOnly? ExpiryDate,
    bool IsVerified=true,bool IsQuarantine=false,bool IsActive=true,string LotCode="",DateOnly? ManufactureDate=null);

/// <summary>Complete physical snapshot; a null age never inflates saleable stock.</summary>
public sealed record SupplierReturnLotBalance(SupplierReturnLotPhysical Lot,string BalanceVersion,DateTimeOffset? ReceivedAt,bool IsOpeningCohort=false)
{
    public bool HasKnownAge=>ReceivedAt.HasValue;
}

public sealed record SupplierReturnLotAllocation(int PurchaseReturnDetailId,long SourcePostingId,int ImportId,int ImportDetailId,
    int WarehouseId,int ProductId,int LotId,int LocationId,decimal Quantity,bool FromRejected,string BalanceVersion);

public sealed record SupplierReturnLotHoldImpact(int ProductId,decimal EligibleBefore,decimal EligibleReturned,decimal ProtectedHeld)
{
    public decimal EligibleAfter=>EligibleBefore-EligibleReturned;
}

/// <summary>A read-only proposal, never a reservation or a stock posting.</summary>
public sealed record SupplierReturnLotPlan(DateOnly WarehouseDate,IReadOnlyList<SupplierReturnLotAllocation> Allocations,
    IReadOnlyList<SupplierReturnLotHoldImpact> HoldImpacts);
