using System.Collections.ObjectModel;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed partial class TransferLotDraftService
{
    internal async Task VerifyFrozenSourceAsync(Guid request,CancellationToken ct)
    {
        if(db.Database.CurrentTransaction is null)throw Invalid("AUDIT","Đọc sổ xuất cần transaction sở hữu ảnh chụp nhận.");
        var saved=await SavedAsync(request,ct)??throw Invalid("AUDIT","Thiếu nháp nguồn của sổ xuất đã chốt.");
        await VerifyReceiptAsync(request,saved,ct);
    }
    private sealed record PolicyRow(int WarehouseId,string WindowsTimeZoneId,bool ExpiryDayInclusive,bool OpeningCohortFifoAllowed,bool PolicyApproved,string? PolicyEvidence,byte[] Version);
    private sealed record PhysicalRow(int ProductId,int LocationId,int LotId,decimal Quantity,string BalanceVersion,string LotCode,DateOnly? ManufactureDate,DateOnly? ExpiryDate,
        bool IsVerified,DateTime? ReceivedAt,bool? HasOpeningCohort,bool IsActive);
    private sealed record HoldRow(int ProductId,decimal Quantity);

    private async Task<TransferLotDraftPreview> ReadLiveAsync(StockTransfer transfer,CancellationToken ct)
    {
        int id=transfer.TransferId,from=transfer.FromWarehouseId,to=transfer.ToWarehouseId;var mode=Mode(from,to);
        if(transfer.Status!="APPROVED"||await db.StockPostings.AnyAsync(x=>x.TransferId==id,ct))throw Invalid("DOCUMENT","Cần phiếu chuyển APPROVED chưa xuất nguồn/ghi sổ.");
        var warehouses=await db.Warehouses.AsNoTracking().Where(x=>x.WarehouseId==from||x.WarehouseId==to).Select(x=>new{x.WarehouseId,x.IsActive}).ToArrayAsync(ct);
        if(warehouses.Length!=(from==to?1:2)||warehouses.Any(x=>!x.IsActive))throw Invalid("WAREHOUSE","Kho nguồn/đích không còn hoạt động.");
        var details=await db.StockTransferDetails.AsNoTracking().Where(x=>x.TransferId==id).OrderBy(x=>x.TransferDetailId).ToArrayAsync(ct);
        if(details.Length is <1 or >50)throw Invalid("SCOPE","Cần đầy đủ 1–50 dòng native của phiếu chuyển.");
        var allIds=details.Select(x=>x.ProductId).Distinct().ToArray();
        var productStates=await db.Products.AsNoTracking().Where(x=>allIds.Contains(x.ProductId)).Select(x=>new{x.ProductId,x.IsActive}).ToArrayAsync(ct);
        if(productStates.Length!=allIds.Length||productStates.Any(x=>!x.IsActive))throw Invalid("SOURCE","SKU trong phiếu đã ngừng hoạt động hoặc thiếu nguồn.");
        var products=await db.Database.SqlQuery<TransferLotDraftProductSnapshot>($"""
            SELECT cfg.ProductId,cfg.ExpiryRequired FROM dbo.ProductLotSettings cfg WHERE cfg.TrackingEnabled=1
             AND EXISTS(SELECT 1 FROM dbo.StockTransferDetails d WHERE d.TransferId={id} AND d.ProductId=cfg.ProductId)
            """).ToArrayAsync(ct);
        products=products.OrderBy(x=>x.ProductId).ToArray();var ids=products.Select(x=>x.ProductId).ToArray();
        if(ids.Length==0)throw Invalid("SCOPE","Phiếu không có SKU đã cấu hình lô trong bản diễn tập; giữ luồng native hiện có.");
        int missingOpening=await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM dbo.ProductLotSettings cfg WHERE cfg.TrackingEnabled=1
             AND EXISTS(SELECT 1 FROM dbo.StockTransferDetails d WHERE d.TransferId={id} AND d.ProductId=cfg.ProductId)
             AND(NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns r WHERE r.WarehouseId={from} AND r.ProductId=cfg.ProductId)
              OR NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns r WHERE r.WarehouseId={to} AND r.ProductId=cfg.ProductId))
            """).SingleAsync(ct);
        if(missingOpening!=0)throw Invalid("OPENING","Phạm vi SKU/kho nguồn–đích chưa có mốc đầu kỳ; không tự mở theo dõi lô.");
        var stock=await db.Stock.AsNoTracking().Where(x=>x.WarehouseId==from&&ids.Contains(x.ProductId)).OrderBy(x=>x.ProductId).ThenBy(x=>x.LocationId).ToArrayAsync(ct);
        int drift=await db.Database.SqlQuery<int>($"""
            SELECT (SELECT COUNT(*) FROM dbo.Stock s OUTER APPLY(SELECT SUM(CONVERT(decimal(28,2),b.Quantity)) AS Quantity FROM dbo.StockLotBalances b
              WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)q WHERE s.WarehouseId={from}
              AND EXISTS(SELECT 1 FROM dbo.StockTransferDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
               WHERE d.TransferId={id} AND d.ProductId=s.ProductId) AND s.Quantity<>ISNULL(q.Quantity,0))
             +(SELECT COUNT(*) FROM dbo.StockLotBalances b WHERE b.WarehouseId={from}
              AND EXISTS(SELECT 1 FROM dbo.StockTransferDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
               WHERE d.TransferId={id} AND d.ProductId=b.ProductId)
              AND NOT EXISTS(SELECT 1 FROM dbo.Stock s WHERE s.WarehouseId=b.WarehouseId AND s.LocationId=b.LocationId AND s.ProductId=b.ProductId)) AS Value
            """).SingleAsync(ct);
        if(drift!=0)throw Invalid("RECONCILIATION","Toàn bộ tồn lô/tổng nguồn chưa khớp, kể cả ô không chọn; dừng để đối soát.");
        var locationIds=details.SelectMany(x=>new[]{x.FromLocationId,x.ToLocationId}).Concat(stock.Select(x=>x.LocationId)).Distinct().ToArray();
        var places=await db.WarehouseLocations.AsNoTracking().Where(x=>locationIds.Contains(x.LocationId)).OrderBy(x=>x.LocationId)
            .Select(x=>new TransferLotLocation(x.LocationId,x.WarehouseId,x.IsQuarantine,x.IsActive)).ToArrayAsync(ct);
        var byLocation=places.ToDictionary(x=>x.LocationId);
        var lines=details.Select(x=>new TransferLotLine(x.TransferDetailId,x.TransferId,x.ProductId,x.FromWarehouseId,x.FromLocationId,x.ToWarehouseId,x.ToLocationId,
            x.Quantity,ids.Contains(x.ProductId),productStates.Single(p=>p.ProductId==x.ProductId).IsActive)).ToArray();
        if(lines.Any(x=>x.FromWarehouseId!=from||x.ToWarehouseId!=to||x.FromLocationId==x.ToLocationId||!DocumentRules.IsAmount(x.Quantity)||x.Quantity<=0
            ||!byLocation.TryGetValue(x.FromLocationId,out var f)||f.WarehouseId!=from||!f.IsActive
            ||!byLocation.TryGetValue(x.ToLocationId,out var t)||t.WarehouseId!=to||!t.IsActive
            ||(mode==TransferLotDraftMode.Ship?(f.IsQuarantine||t.IsQuarantine):(f.IsQuarantine&&!t.IsQuarantine))))
            throw Invalid("SOURCE","Kho/ô, số lượng hoặc trạng thái cách ly native không còn hợp lệ.");
        var physical=await db.Database.SqlQuery<PhysicalRow>($"""
            SELECT b.ProductId,b.LocationId,b.LotId,b.Quantity,CONVERT(varchar(16),CONVERT(binary(8),b.Version),2) AS BalanceVersion,lot.LotCode,lot.ManufactureDate,lot.ExpiryDate,
             lot.IsVerified,age.ReceivedAt,age.HasOpeningCohort,CONVERT(bit,CASE WHEN p.IsActive=1 AND w.IsActive=1 AND loc.IsActive=1 THEN 1 ELSE 0 END) AS IsActive
            FROM dbo.StockLotBalances b JOIN dbo.InventoryLots lot ON lot.LotId=b.LotId AND lot.ProductId=b.ProductId
             JOIN dbo.Products p ON p.ProductId=b.ProductId JOIN dbo.Warehouses w ON w.WarehouseId=b.WarehouseId
             JOIN dbo.WarehouseLocations loc ON loc.LocationId=b.LocationId AND loc.WarehouseId=b.WarehouseId
             LEFT JOIN dbo.LotWarehouseAges age ON age.WarehouseId=b.WarehouseId AND age.ProductId=b.ProductId AND age.LotId=b.LotId
            WHERE b.WarehouseId={from} AND EXISTS(SELECT 1 FROM dbo.StockTransferDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
             WHERE d.TransferId={id} AND d.ProductId=b.ProductId)
            """).ToArrayAsync(ct);
        physical=physical.OrderBy(x=>x.ProductId).ThenBy(x=>x.LocationId).ThenBy(x=>x.LotId).ToArray();
        var balances=physical.Select(x=>new TransferLotBalance(new(x.LotId,x.ProductId,x.LotCode,x.ManufactureDate,x.ExpiryDate,x.IsVerified),from,x.LocationId,
            x.Quantity,x.BalanceVersion,x.ReceivedAt is DateTime at?new DateTimeOffset(DateTime.SpecifyKind(at,DateTimeKind.Utc)):null,x.HasOpeningCohort??false,x.IsActive)).ToArray();
        var holds=await db.Database.SqlQuery<HoldRow>($"""
            SELECT d.ProductId,CONVERT(decimal(28,2),SUM(r.Held)) AS Quantity FROM dbo.SalesReservations r
             JOIN dbo.SalesOrderDetails d ON d.SalesOrderDetailId=r.SalesOrderDetailId JOIN dbo.SalesOrders o ON o.SalesOrderId=d.SalesOrderId
            WHERE o.WarehouseId={from} AND EXISTS(SELECT 1 FROM dbo.StockTransferDetails t JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=t.ProductId AND cfg.TrackingEnabled=1
             WHERE t.TransferId={id} AND t.ProductId=d.ProductId) GROUP BY d.ProductId
            """).ToArrayAsync(ct);
        holds=holds.OrderBy(x=>x.ProductId).ToArray();
        var required=products.ToDictionary(x=>x.ProductId,x=>x.ExpiryRequired);var held=ids.ToDictionary(x=>x,x=>holds.SingleOrDefault(h=>h.ProductId==x)?.Quantity??0);
        var policy=await db.Database.SqlQuery<PolicyRow>($"SELECT WarehouseId,WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,PolicyEvidence,Version FROM dbo.WarehouseLotPolicies WHERE WarehouseId={from}").SingleOrDefaultAsync(ct)
            ??throw Invalid("POLICY","Thiếu policy kho nguồn được xác nhận.");
        var rule=new WarehouseLotPolicy(from,policy.WindowsTimeZoneId,policy.ExpiryDayInclusive,policy.OpeningCohortFifoAllowed,policy.PolicyApproved,policy.PolicyEvidence);
        var utc=await db.Database.SqlQuery<DateTime>($"SELECT SYSUTCDATETIME() AS Value").SingleAsync(ct);var now=new DateTimeOffset(DateTime.SpecifyKind(utc,DateTimeKind.Utc));DateOnly day;
        try{day=WarehouseLotClock.LocalDate(now,rule);}catch(Exception e)when(e is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException){throw Invalid("POLICY","Ngày kho/múi giờ/policy nguồn chưa hợp lệ.");}
        DateOnly? sqlDay=await db.Database.SqlQuery<DateOnly?>($"SELECT CONVERT(date,{utc} AT TIME ZONE 'UTC' AT TIME ZONE z.name) AS Value FROM sys.time_zone_info z WHERE z.name={policy.WindowsTimeZoneId}").SingleOrDefaultAsync(ct);
        if(sqlDay!=day)throw Invalid("POLICY","Ngày SQL/.NET của kho nguồn không khớp.");
        int revision=await db.Database.SqlQuery<int>($"SELECT ISNULL(MAX(Revision),0) AS Value FROM dbo.TransferLotDrafts WHERE TransferId={id}").SingleAsync(ct);
        var document=new TransferLotDocument(id,from,to,transfer.Status,true,true);
        var plan=mode==TransferLotDraftMode.Ship?TransferLotPlanner.PlanDispatch(document,rule,now,lines,places,balances,required,held):null;
        string source=DraftVersion.For("TRANSFER_LOT_SOURCE_V1",transfer,document,lines,stock,places,physical,products,holds);
        return new(mode,source,Convert.ToHexString(policy.Version),revision,day,now,rule,document,Array.AsReadOnly(lines),Array.AsReadOnly(places),Array.AsReadOnly(balances),
            new ReadOnlyDictionary<int,bool>(required),new ReadOnlyDictionary<int,decimal>(held),plan);
    }

    private async Task VerifyReceiptAsync(Guid request,Saved h,CancellationToken ct)
    {
        var native=await db.Database.SqlQuery<TransferLotDraftNativeSnapshot>($"SELECT TransferDetailId,ProductId,FromLocationId,ToLocationId,Quantity,IsTracked,ProductActive,FromQuarantine,ToQuarantine FROM dbo.TransferLotDraftNativeLines WHERE RequestId={request}").ToArrayAsync(ct);
        var products=await db.Database.SqlQuery<TransferLotDraftProductSnapshot>($"SELECT ProductId,ExpiryRequired FROM dbo.TransferLotDraftProducts WHERE RequestId={request}").ToArrayAsync(ct);
        var allocations=await db.Database.SqlQuery<TransferLotDraftAllocationSnapshot>($"""
            SELECT TransferDetailId,ProductId,LotId,FromLocationId,ToLocationId,Quantity,CONVERT(varchar(16),CONVERT(binary(8),ExpectedBalanceVersion),2) AS BalanceVersion,
             LotCode,ManufactureDate,ExpiryDate,IsVerified,SourceReceivedAt,IsOpeningCohort FROM dbo.TransferLotDraftAllocations WHERE RequestId={request}
            """).ToArrayAsync(ct);
        if(native.Length!=h.NativeCount||native.Count(x=>x.IsTracked)!=h.TrackedCount||products.Length!=h.ProductCount||allocations.Length!=h.AllocationCount
            ||!native.Where(x=>x.IsTracked).Select(x=>x.ProductId).Distinct().Order().SequenceEqual(products.Select(x=>x.ProductId).Order())
            ||native.Any(x=>!x.ProductActive||!DocumentRules.IsAmount(x.Quantity)||x.Quantity<=0
                ||(x.IsTracked?allocations.Where(a=>a.TransferDetailId==x.TransferDetailId).Sum(a=>a.Quantity)!=x.Quantity:allocations.Any(a=>a.TransferDetailId==x.TransferDetailId)))
            ||allocations.Any(a=>!native.Any(n=>n.IsTracked&&n.TransferDetailId==a.TransferDetailId&&n.ProductId==a.ProductId&&n.FromLocationId==a.FromLocationId&&n.ToLocationId==a.ToLocationId)))
            throw Invalid("AUDIT","Receipt thiếu hoặc lệch dữ liệu native/SKU/phân bổ đã commit; cần đối soát trước khi replay.");
        var mode=h.Mode=="M"?TransferLotDraftMode.Move:h.Mode=="S"?TransferLotDraftMode.Ship:throw Invalid("AUDIT","Receipt có loại chuyển không hợp lệ.");
        var intent=allocations.Select(x=>new TransferLotDraftInput(x.TransferDetailId,x.LotId,x.Quantity,x.BalanceVersion)).ToArray();
        if(TransferLotDraftRequest.Hash(mode,h.TransferId,h.ExpectedRevision,h.SourceVersion,Convert.ToHexString(h.PolicyVersion),h.WarehouseDate,intent)!=h.RequestHash
            ||TransferLotDraftRequest.SealHash(Seal(h),native,products,allocations)!=h.FrozenHash)
            throw Invalid("AUDIT","Hash receipt không khớp toàn bộ dữ liệu đã đóng băng; không tự lưu lại.");
    }

    private async Task EnsureDayAsync(TransferLotDraftPreview live,CancellationToken ct)
    {
        byte[] version=Convert.FromHexString(live.PolicyVersion);
        DateOnly? current=await db.Database.SqlQuery<DateOnly?>($"""
            SELECT CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE z.name) AS Value
            FROM dbo.WarehouseLotPolicies p JOIN sys.time_zone_info z ON z.name=p.WindowsTimeZoneId
            WHERE p.WarehouseId={live.Document.FromWarehouseId} AND p.PolicyApproved=1 AND p.Version={version}
            """).SingleOrDefaultAsync(ct);
        if(current!=live.WarehouseDate)throw Invalid("STALE_DAY","Ngày kho/policy đã đổi trong lúc lưu; transaction được rollback, không tự gửi lại.");
    }
}
