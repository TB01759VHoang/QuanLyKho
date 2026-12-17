namespace QuanLyKho.Models;

public sealed record CustomerReturnLotOrigin(long PostingId,int ExportId,int ExportDetailId,int WarehouseId,int ProductId,int LotId,
    decimal ExportedQuantity,decimal ReturnedQuantity,string LotCode="",DateOnly? ManufactureDate=null,DateOnly? ExpiryDate=null);
public sealed record CustomerReturnLotSource(int ReturnDetailId,int WarehouseId,int ExportId,int ExportDetailId,int ProductId,
    int LocationId,decimal Quantity,string Condition,string ProductLabel="");
public sealed record CustomerReturnLotInput(int ReturnDetailId,long SourcePostingId,int LotId,decimal Quantity);
public sealed record CustomerReturnLotAllocation(int ReturnDetailId,long SourcePostingId,int ExportId,int ExportDetailId,
    int WarehouseId,int ProductId,int LotId,int LocationId,decimal Quantity,string Condition);
