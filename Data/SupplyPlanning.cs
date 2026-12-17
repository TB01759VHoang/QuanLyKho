using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace QuanLyKho.Data;

public sealed record SupplyArrival(int WarehouseId,int ProductId,int PurchaseOrderId,string OrderCode,DateOnly ExpectedOn,decimal Pending);

public sealed record WaitingReceipt(int ImportId,string ImportCode,int? PurchaseOrderId,int WarehouseId,int ProductId,decimal Quantity);
public sealed record WaitingOrder(int WarehouseId,int ProductId,int PurchaseOrderId,string OrderCode,decimal Quantity,string OwnerName);
public sealed record ReceiptInspector(int WarehouseId,int UserId,string UserName);
public sealed record InspectionTask(int ImportId,string ImportCode,string WarehouseCode,int WarehouseId,string ProductCode,string ProductName,string UnitName,
    decimal Quantity,decimal Shortage,string? Owner);
public sealed record InspectionQueue(InspectionTask[] Tasks,ReceiptInspector[] Inspectors);
public sealed record StockBand(int WarehouseId,int ProductId,decimal Minimum,decimal Target,decimal Eligible,decimal Safety,decimal? Maximum,string Band)
{
    private static bool Whole(decimal n)=>DocumentRules.IsAmount(n)&&decimal.Truncate(n)==n;
    public static bool Valid(decimal safety, decimal minimum, decimal target, decimal? maximum) =>
        Whole(safety) && Whole(minimum) && Whole(target)
        && safety<=minimum && minimum<=target && (maximum is null || Whole(maximum.Value) && target<=maximum.Value);
    public const string Help="Nhập số nguyên không âm theo thứ tự an toàn ≤ tối thiểu ≤ mục tiêu ≤ tối đa. Có thể để trống tối đa.";
    public static IQueryable<StockBand> Query(WarehouseDbContext db)=>db.Database.SqlQueryRaw<StockBand>(
        "SELECT WarehouseId,ProductId,Minimum,Target,Eligible,Safety,Maximum,Band FROM dbo.StockBands");
    public static Task<bool> Installed(WarehouseDbContext db,CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.StockBands','V') IS NOT NULL").AnyAsync(ct);
}
public sealed class SupplyRow
{
    public int WarehouseId { get; set; }
    public string WarehouseCode { get; set; } = "";
    public int ProductId { get; set; }
    public string ProductCode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string UnitName { get; set; } = "";
    public bool Enabled { get; set; }
    public decimal Minimum { get; set; }
    public decimal Target { get; set; }
    [NotMapped] public StockBand? Limits {get;set;}
    public decimal Eligible { get; set; }
    public decimal Held { get; set; }
    public decimal Available { get; set; }
    public decimal SalesDemand { get; set; }
    public decimal DepartmentDemand { get; set; }
    public int? SupplierId { get; set; }
    public string? SupplierName { get; set; }
    public int? LeadDays { get; set; }
    public decimal Multiple { get; set; }
    public decimal MinOrder { get; set; }
    public decimal Incoming { get; set; }
    [NotMapped] public IReadOnlyList<SupplyArrival> Arrivals { get; set; } = [];
    [NotMapped] public WaitingReceipt[] Waiting {get;set;}=[];
    [NotMapped] public WaitingOrder[] Drafts {get;set;}=[];
    [NotMapped] public decimal IfAccepted=>Calculate(Projected+Waiting.GroupBy(w=>w.PurchaseOrderId).Sum(g=>
        Math.Max(0,g.Sum(w=>w.Quantity)-Arrivals.Where(a=>a.PurchaseOrderId==g.Key).Sum(a=>a.Pending))));
    [NotMapped] public decimal Projected => Available + Incoming - SalesDemand - DepartmentDemand;
    [NotMapped] public decimal Suggested=>Calculate(Projected);
    public decimal Calculate(decimal projected)
    {
        if(!Enabled||projected>=Minimum)return 0;
        var size=Multiple>0?Multiple:1;
        return decimal.Ceiling(Math.Max(MinOrder,Target-projected)/size)*size;
    }
}

public static class SupplyPlanning
{
    public static async Task<IQueryable<WaitingOrder>> Drafts(WarehouseDbContext db,CancellationToken ct)
    {
        if(await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.PendingBuyers') IS NOT NULL").AnyAsync(ct))
            return db.Database.SqlQueryRaw<WaitingOrder>("SELECT WarehouseId,ProductId,PurchaseOrderId,OrderCode,Quantity,OwnerName FROM dbo.PendingBuyers");
        return from o in db.PurchaseOrders join d in db.PurchaseOrderDetails on o.PurchaseOrderId equals d.PurchaseOrderId
               where o.Status=="NEW" select new WaitingOrder(o.WarehouseId,d.ProductId,o.PurchaseOrderId,o.OrderCode,d.Quantity,"Chưa ghi nhận");
    }
    public static Task<bool> HasReceiptsAsync(WarehouseDbContext db,CancellationToken ct)=>
        db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.WaitingReceipts') IS NOT NULL").AnyAsync(ct);
    public static IQueryable<WaitingReceipt> Waiting(WarehouseDbContext db)=>
        db.Database.SqlQueryRaw<WaitingReceipt>("SELECT ImportId,ImportCode,PurchaseOrderId,WarehouseId,ProductId,Quantity FROM dbo.WaitingReceipts");
    public static Task<bool> InstalledAsync(WarehouseDbContext db,CancellationToken ct) =>
        db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.ConfirmedPurchaseBalance','V') IS NOT NULL").AnyAsync(ct);

    public static IQueryable<SupplyRow> Query(WarehouseDbContext db,DateOnly day) =>
        db.Database.SqlQuery<SupplyRow>($"""
            SELECT b.*,vendor.SupplierId,vendor.SupplierName,vendor.LeadDays,
                ISNULL(vendor.OrderMultiple,1) AS Multiple, ISNULL(vendor.MinOrderQuantity,0) AS MinOrder,
                ISNULL(incoming.Quantity,0) AS Incoming
            FROM dbo.WarehouseSupply b
            OUTER APPLY(
                SELECT TOP(1) s.SupplierId,s.SupplierName,
                    COALESCE(offer.LeadTimeDays,s.DefaultLeadTimeDays) AS LeadDays,
                    offer.OrderMultiple,offer.MinOrderQuantity
                FROM dbo.ProductSuppliers offer JOIN dbo.Suppliers s ON s.SupplierId=offer.SupplierId
                WHERE offer.ProductId=b.ProductId AND s.IsActive=1 AND offer.IsActive=1 AND offer.PurchasePrice>0
                    AND (offer.ValidFrom IS NULL OR offer.ValidFrom<={day}) AND (offer.ValidTo IS NULL OR offer.ValidTo>={day})
                ORDER BY ISNULL(COALESCE(offer.LeadTimeDays,s.DefaultLeadTimeDays),2147483647),s.SupplierId
            ) vendor
            OUTER APPLY(
                SELECT SUM(p.Pending) Quantity FROM dbo.ConfirmedPurchaseBalance p
                WHERE p.WarehouseId=b.WarehouseId AND p.ProductId=b.ProductId
                    AND p.ExpectedOn BETWEEN {day} AND DATEADD(day,ISNULL(vendor.LeadDays,0),{day})
            ) incoming
            """);
}
