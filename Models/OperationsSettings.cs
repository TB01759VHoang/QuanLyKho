namespace QuanLyKho.Models;

public sealed record WarehouseOperationRow(int WarehouseId, string WarehouseCode, string WarehouseName,
    byte ReservationMode, bool RecountEnabled);
public sealed record WarehouseReservationGap(int WarehouseId, string WarehouseCode, string ProductCode,
    decimal Demand, decimal Available);
public sealed record OperationsSettings(IReadOnlyList<WarehouseOperationRow> Warehouses,
    IReadOnlyList<WarehouseReservationGap> Shortages, bool MultiUnitEnabled)
{
    public ReservationSource[] Orders {get;init;}=[];
}
public sealed record ReservationSource(int WarehouseId,string ProductCode,int SalesOrderId,string OrderCode,decimal Pending);

