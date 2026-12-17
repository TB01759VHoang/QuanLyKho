using Microsoft.EntityFrameworkCore;

namespace QuanLyKho.Data;

public sealed record ReceivingRow(int PurchaseOrderId,string OrderCode,int SupplierId,int WarehouseId,DateOnly OrderDate,string Status,string Stage);

public static class ReceivingProgress
{
    public static readonly string[] Stages=["NEW","APPROVED","PARTIAL","COMPLETED","CLOSED","CANCELLED"];
    public static string Label(string? stage)=>stage switch
    {
        "NEW"=>"Chờ duyệt", "APPROVED"=>"Đã duyệt, chờ nhận", "PARTIAL"=>"Đã nhận một phần",
        "COMPLETED"=>"Đã nhận đủ", "CLOSED"=>"Đã đóng phần thiếu", "CANCELLED"=>"Đã hủy", _=>"Chưa xác định"
    };
    public static string Tone(string stage)=>stage switch
    {
        "COMPLETED"=>"success","PARTIAL"=>"warning","CANCELLED"=>"danger","APPROVED"=>"info",_=>"muted"
    };
    // Keep approval status intact. A closed shortage is never a successful receipt.
    public static async Task<IQueryable<ReceivingRow>> Orders(WarehouseDbContext db,CancellationToken ct)
    {
        bool dock=await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.PurchaseProgress') IS NOT NULL").AnyAsync(ct);
        const string fallback="""
            SELECT d.PurchaseOrderId,d.Quantity,ISNULL(SUM(a.GoodQuantity),0) Good,0 Closed
            FROM dbo.PurchaseOrderDetails d LEFT JOIN dbo.ReceiptAllocations a ON a.OrderDetailId=d.OrderDetailId
            GROUP BY d.PurchaseOrderId,d.OrderDetailId,d.Quantity
            """;
        const string progress="SELECT PurchaseOrderId,Quantity,Good,Closed FROM dbo.PurchaseProgress";
        const string head="""
            SELECT o.PurchaseOrderId,o.OrderCode,o.SupplierId,o.WarehouseId,o.OrderDate,o.Status,
              CASE WHEN o.Status IN ('NEW','CANCELLED') THEN o.Status
              WHEN p.FullLines=p.Lines THEN 'COMPLETED'
              WHEN p.Finished=p.Lines THEN 'CLOSED'
              WHEN p.Started>0 THEN 'PARTIAL' ELSE 'APPROVED' END Stage
            FROM dbo.PurchaseOrders o LEFT JOIN (
              SELECT PurchaseOrderId,COUNT(*) Lines,SUM(CASE WHEN Good>=Quantity THEN 1 ELSE 0 END) FullLines,
                SUM(CASE WHEN Good+Closed>=Quantity THEN 1 ELSE 0 END) Finished,
                SUM(CASE WHEN Good>0 THEN 1 ELSE 0 END) Started
              FROM (
            """;
        const string tail=") q GROUP BY PurchaseOrderId) p ON p.PurchaseOrderId=o.PurchaseOrderId";
        return dock?db.Database.SqlQueryRaw<ReceivingRow>(head+progress+tail):db.Database.SqlQueryRaw<ReceivingRow>(head+fallback+tail);
    }
}
