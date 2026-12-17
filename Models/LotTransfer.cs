namespace QuanLyKho.Models;

/// <summary>Complete server-owned native transfer context, including untracked lines.</summary>
public sealed record TransferLotDocument(int TransferId,int FromWarehouseId,int ToWarehouseId,string Status,bool FromWarehouseActive=true,bool ToWarehouseActive=true);
public sealed record TransferLotLine(int TransferDetailId,int TransferId,int ProductId,int FromWarehouseId,int FromLocationId,
    int ToWarehouseId,int ToLocationId,decimal Quantity,bool IsTracked=true,bool ProductActive=true);
public sealed record TransferLotLocation(int LocationId,int WarehouseId,bool IsQuarantine,bool IsActive=true);

/// <summary>Complete physical scope; absent arrival provenance is not a fabricated FIFO timestamp.</summary>
public sealed record TransferLotBalance(LotReceiptIdentity Lot,int WarehouseId,int LocationId,decimal Quantity,string BalanceVersion,
    DateTimeOffset? ReceivedAt,bool IsOpeningCohort=false,bool IsActive=true);
public sealed record TransferLotDispatchAllocation(int TransferId,int TransferDetailId,int FromWarehouseId,int FromLocationId,
    int ToWarehouseId,int ToLocationId,LotReceiptIdentity Lot,decimal Quantity,string BalanceVersion,DateTimeOffset SourceReceivedAt,bool IsOpeningCohort);
public sealed record TransferLotDispatchPlan(DateOnly WarehouseDate,bool RequiresSourceReallocation,
    IReadOnlyList<LotPick> SuggestedPicks,IReadOnlyList<TransferLotDispatchAllocation> Allocations);

public sealed record TransferLotMoveInput(int TransferDetailId,int LotId,decimal Quantity,string ExpectedBalanceVersion);
public sealed record TransferLotMoveAllocation(int TransferId,int TransferDetailId,int WarehouseId,int FromLocationId,int ToLocationId,
    LotReceiptIdentity Lot,decimal Quantity,string SourceBalanceVersion);
public sealed record TransferLotMoveDelta(int WarehouseId,int LocationId,int ProductId,int LotId,decimal OutQuantity,decimal InQuantity,
    decimal AfterQuantity,string? BalanceVersion);
public sealed record TransferLotMoveHoldImpact(int ProductId,decimal EligibleBefore,decimal EligibleAfter,decimal ProtectedHeld);
public sealed record TransferLotMovePlan(DateOnly WarehouseDate,IReadOnlyList<TransferLotMoveAllocation> Allocations,
    IReadOnlyList<TransferLotMoveDelta> BalanceDeltas,IReadOnlyList<TransferLotMoveHoldImpact> HoldImpacts);

/// <summary>Frozen posted dispatch. Lot identity and native source/destination cannot be inferred from current stock.</summary>
public sealed record TransferLotShipment(long PostingId,int TransferId,int FromWarehouseId,int ToWarehouseId,int EmployeeId,DateTimeOffset ShippedAtUtc);
public sealed record TransferLotOrigin(long ShipmentItemId,long PostingId,int TransferId,int TransferDetailId,int FromWarehouseId,int FromLocationId,
    int ToWarehouseId,int ToLocationId,LotReceiptIdentity Lot,decimal Quantity);
public sealed record TransferLotSettlement(long PostingId,int TransferReceiptId,int TransferId,int TransferDetailId,long ShipmentItemId,int ProductId,int LotId,
    decimal Quantity,decimal LostQuantity,int EmployeeId,DateTimeOffset RecordedAtUtc,int? LossConfirmedByEmployeeId,string? Note);
public sealed record TransferLotNativeProgress(int TransferDetailId,decimal Received,decimal Lost,decimal Pending);

public sealed record TransferLotReceiveInput(long ShipmentItemId,decimal Quantity,decimal LostQuantity);
public sealed record TransferLotNativeReceiveInput(int TransferDetailId,decimal Quantity,decimal LostQuantity);
/// <summary>Derived from current server permissions/warehouse assignments, never accepted as request flags.</summary>
public sealed record TransferLotReceiveAuthority(int EmployeeId,bool HasSourceWarehouse,bool HasDestinationWarehouse,bool CanReceive,bool CanConfirmLoss);
public sealed record TransferLotReceiveAllocation(TransferLotOrigin Origin,decimal Quantity,decimal LostQuantity,
    DateTimeOffset? ArrivalAtUtc,string? ExpectedDestinationBalanceVersion,int ConfirmedByEmployeeId,int? LossConfirmedByEmployeeId);
public sealed record TransferLotDestinationDelta(int WarehouseId,int LocationId,int ProductId,int LotId,decimal Quantity,string? BalanceVersion);
public sealed record TransferLotTransitProgress(long ShipmentItemId,int TransferDetailId,int ProductId,int LotId,decimal Shipped,decimal Received,decimal Lost,decimal Pending);
/// <summary>Proposal only. Native replay, atomic posting, source tokens and locking remain mandatory in the adapter/helper.</summary>
public sealed record TransferLotReceiptPlan(DateOnly WarehouseDate,int ConfirmedByEmployeeId,string? Note,bool IsComplete,
    IReadOnlyList<TransferLotReceiveAllocation> Allocations,IReadOnlyList<TransferLotDestinationDelta> DestinationDeltas,
    IReadOnlyList<TransferLotTransitProgress> LotProgress,IReadOnlyList<TransferLotNativeProgress> NativeProgress);
