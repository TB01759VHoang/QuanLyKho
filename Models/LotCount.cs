namespace QuanLyKho.Models;

/// <summary>Server-loaded context for the complete warehouse stock of the selected tracked SKUs.</summary>
public sealed record LotCountSession(int StockCheckId,int WarehouseId,int CreatedByEmployeeId,
    DateTimeOffset CapturedAt,bool EnforceRecount);

public sealed record LotCountCell(int StockCheckDetailId,int WarehouseId,int LocationId,int ProductId,
    decimal SystemQuantity,DateTime StockVersion);

/// <summary>Includes zero, unknown, expired and quarantined balances. Never an eligibility-filtered list.</summary>
public sealed record LotCountBalance(int StockCheckDetailId,int LotId,int WarehouseId,int LocationId,int ProductId,
    decimal Quantity,string BalanceVersion,bool IsVerified,bool IsUnknown,bool IsQuarantine,bool IsActive,
    DateOnly? ExpiryDate,DateTimeOffset? ReceivedAt,bool IsOpeningCohort=false,string? LotCode=null,DateOnly? ManufactureDate=null);

public sealed class LotCountSnapshot
{
    public LotCountSession Session { get; }
    public IReadOnlyList<LotCountCell> Cells { get; }
    public IReadOnlyList<LotCountBalance> Balances { get; }

    internal LotCountSnapshot(LotCountSession session,LotCountCell[] cells,LotCountBalance[] balances)
    {
        Session=session;Cells=Array.AsReadOnly(cells);Balances=Array.AsReadOnly(balances);
    }
}

/// <summary>A null LotId is an explicit zero observation of a cell with no lot balance rows, never a manufactured lot.</summary>
public sealed record LotCountFirst(int StockCheckDetailId,int? LotId,decimal Quantity,int EmployeeId,DateTimeOffset RecordedAt);

/// <summary>The second count retains the exact first count that the independent counter reviewed.</summary>
public sealed record LotCountSecond(int StockCheckDetailId,int? LotId,decimal Quantity,int EmployeeId,DateTimeOffset RecordedAt,
    decimal FirstQuantity,int FirstEmployeeId,DateTimeOffset FirstRecordedAt);

public sealed record LotCountCellResult(int StockCheckDetailId,int WarehouseId,int LocationId,int ProductId,
    decimal SystemQuantity,decimal FirstQuantity,decimal SecondQuantity)
{
    public decimal QuantityChange=>SecondQuantity-SystemQuantity;
}

public sealed record LotCountDelta(int StockCheckDetailId,int LotId,int WarehouseId,int LocationId,int ProductId,
    decimal Before,decimal After,string ExpectedBalanceVersion)
{
    public decimal QuantityChange=>After-Before;
}

public sealed record LotCountHoldImpact(int ProductId,decimal EligibleBefore,decimal EligibleAfterFirst,
    decimal EligibleAfterSecond,decimal ProtectedHeld)
{
    public bool FirstCountHasShortage=>EligibleAfterFirst<ProtectedHeld;
}

/// <summary>A review proposal only. It does not authorize, persist or post an adjustment.</summary>
public sealed record LotCountPlan(int StockCheckId,int WarehouseId,int ReviewedByEmployeeId,DateOnly WarehouseDate,
    IReadOnlyList<LotCountCellResult> Cells,IReadOnlyList<LotCountDelta> Deltas,IReadOnlyList<LotCountHoldImpact> HoldImpacts)
{
    public bool RequiresPosting=>Deltas.Count>0;
}
