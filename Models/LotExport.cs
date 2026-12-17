namespace QuanLyKho.Models;

public sealed record LotExportSource(int ExportDetailId,int WarehouseId,int LocationId,int ProductId,decimal BaseQuantity);
public sealed record LotExportCandidate(LotCandidate Lot,string BalanceVersion,bool IsOpeningCohort=false);
public sealed record LotExportAllocation(int ExportDetailId,int WarehouseId,int LocationId,int ProductId,int LotId,
    decimal BaseQuantity,string BalanceVersion);
/// <summary>Reallocation means the native source lines must be rebuilt/revalidated before saving/posting.</summary>
public sealed record LotExportPlan(DateOnly WarehouseDate,bool RequiresSourceReallocation,
    IReadOnlyList<LotPick> SuggestedPicks,IReadOnlyList<LotExportAllocation> Allocations);
