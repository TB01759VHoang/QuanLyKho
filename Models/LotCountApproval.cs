namespace QuanLyKho.Models;

public sealed record LotCountNativeState(int StockCheckDetailId,int WarehouseId,int LocationId,int ProductId,bool IsTracked,
    decimal SystemQuantity,decimal? ActualQuantity,int? CountedByEmployeeId,DateTime? CountedAt,DateTime? SnapshotStockVersion,
    decimal? CurrentQuantity,DateTime? CurrentStockVersion);
public sealed record LotCountNativeRecount(int StockCheckDetailId,decimal FirstQuantity,decimal Quantity,int EmployeeId,DateTime RecordedAt);
public sealed record LotCountNativeGap(int ProductId,decimal AfterFirstCount,decimal AfterRecount);
public sealed record LotCountApprovedCell(int StockCheckDetailId,int WarehouseId,int LocationId,int ProductId,bool IsTracked,
    decimal SystemQuantity,decimal FirstQuantity,decimal SecondQuantity,int FirstEmployeeId,DateTime FirstRecordedAt,
    int? SecondEmployeeId,DateTime? SecondRecordedAt,DateTime StockVersion)
{
    public decimal QuantityChange=>SecondQuantity-SystemQuantity;
}
public sealed record LotCountApprovalPlan(int StockCheckId,int WarehouseId,int ReviewedByEmployeeId,DateOnly WarehouseDate,
    LotCountPlan Lots,IReadOnlyList<LotCountApprovedCell> Cells)
{
    public bool RequiresPosting=>Lots.RequiresPosting||Cells.Any(x=>x.QuantityChange!=0);
    public int NativeDeltaCount=>Cells.Count(x=>x.QuantityChange!=0);
}
