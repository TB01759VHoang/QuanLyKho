using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed partial class TransferLotReceiveDraftService
{
    private sealed record ShipmentRow(long PostingId,Guid DraftRequestId,int TransferId,int FromWarehouseId,int ToWarehouseId,int PostedBy,DateTime PostedAt,
        int NativeCount,int ProductCount,int AllocationCount);
    private sealed record OriginRow(long ShipmentItemId,long PostingId,int TransferId,int TransferDetailId,int FromWarehouseId,int FromLocationId,int ToWarehouseId,int ToLocationId,
        int ProductId,int LotId,decimal Quantity,string LotCode,DateOnly? ManufactureDate,DateOnly? ExpiryDate,bool IsVerified);
    private sealed record PhysicalRow(int ProductId,int LocationId,int LotId,decimal Quantity,string BalanceVersion,DateTime? ReceivedAt,bool? HasOpeningCohort,bool IsActive);
    private sealed record SettlementRow(long PostingId,int TransferReceiptId,int TransferId,int TransferDetailId,long ShipmentItemId,int ProductId,int LotId,
        decimal Quantity,decimal LostQuantity,int EmployeeId,DateTime RecordedAtUtc,DateTime? ArrivalAtUtc,int? LossConfirmedByEmployeeId,string? Note);
    private sealed record HistoryRow(long PostingId,Guid RequestId,int TransferReceiptId,int TransferDetailId,decimal Quantity,decimal LostQuantity,int EmployeeId,DateTime PostedAt,string? Note);
    private sealed record PolicyRow(string WindowsTimeZoneId,bool ExpiryDayInclusive,bool OpeningCohortFifoAllowed,bool PolicyApproved,string? PolicyEvidence,byte[] Version);

    private async Task<TransferLotReceiveDraftPreview> ReadLiveAsync(StockTransfer transfer,TransferLotReceiveAuthority authority,CancellationToken ct)
    {
        int id=transfer.TransferId,from=transfer.FromWarehouseId,to=transfer.ToWarehouseId;
        if(transfer.Status!="IN_TRANSIT"||from==to)throw Invalid("DOCUMENT","Cần phiếu hai kho IN_TRANSIT đã xuất nguồn.");
        var shipment=await db.Database.SqlQuery<ShipmentRow>($"""
            SELECT s.PostingId,s.DraftRequestId,s.TransferId,s.FromWarehouseId,s.ToWarehouseId,p.PostedBy,p.PostedAt,d.NativeCount,d.ProductCount,d.AllocationCount
            FROM dbo.TransferLotPostings s JOIN dbo.StockPostings p ON p.PostingId=s.PostingId AND p.TransferId=s.TransferId AND p.IsTransferDispatch=1
             JOIN dbo.TransferLotDrafts d ON d.RequestId=s.DraftRequestId AND d.TransferId=s.TransferId AND d.Mode='S'
              AND d.FromWarehouseId=s.FromWarehouseId AND d.ToWarehouseId=s.ToWarehouseId
            WHERE s.TransferId={id} AND s.Mode='S'
            """).SingleOrDefaultAsync(ct)??throw Invalid("LEGACY_PROVENANCE","Phiếu đang đi đường thiếu sổ xuất lô bất biến; không suy diễn từ tồn hiện tại.");
        if(shipment.FromWarehouseId!=from||shipment.ToWarehouseId!=to)throw Invalid("SHIPMENT","Kho phiếu không còn khớp sổ xuất nguồn.");
        await new TransferLotDraftService(db).VerifyFrozenSourceAsync(shipment.DraftRequestId,ct);
        var frozen=await db.Database.SqlQuery<TransferLotDraftNativeSnapshot>($"SELECT TransferDetailId,ProductId,FromLocationId,ToLocationId,Quantity,IsTracked,ProductActive,FromQuarantine,ToQuarantine FROM dbo.TransferLotDraftNativeLines WHERE RequestId={shipment.DraftRequestId}").ToArrayAsync(ct);
        var details=await db.StockTransferDetails.AsNoTracking().Where(x=>x.TransferId==id).OrderBy(x=>x.TransferDetailId).ToArrayAsync(ct);
        if(details.Length!=shipment.NativeCount||frozen.Length!=shipment.NativeCount||details.Length is <1 or >50)throw Invalid("LEGACY_PROVENANCE","Thiếu dòng native hoặc snapshot đầy đủ của lần xuất nguồn.");
        var productIds=details.Select(x=>x.ProductId).Distinct().ToArray();
        var states=await db.Products.AsNoTracking().Where(x=>productIds.Contains(x.ProductId)).Select(x=>new{x.ProductId,x.IsActive}).ToArrayAsync(ct);
        var products=await db.Database.SqlQuery<TransferLotDraftProductSnapshot>($"""
            SELECT cfg.ProductId,cfg.ExpiryRequired FROM dbo.ProductLotSettings cfg WHERE cfg.TrackingEnabled=1
             AND EXISTS(SELECT 1 FROM dbo.StockTransferDetails n WHERE n.TransferId={id} AND n.ProductId=cfg.ProductId)
            """).ToArrayAsync(ct);
        products=products.OrderBy(x=>x.ProductId).ToArray();var tracked=products.Select(x=>x.ProductId).ToArray();
        if(states.Length!=productIds.Length||products.Length!=shipment.ProductCount||products.Length==0||details.Any(n=>
            !frozen.Any(f=>f.TransferDetailId==n.TransferDetailId&&f.ProductId==n.ProductId&&f.FromLocationId==n.FromLocationId&&f.ToLocationId==n.ToLocationId
                &&f.Quantity==n.Quantity&&f.IsTracked==tracked.Contains(n.ProductId))||n.FromWarehouseId!=from||n.ToWarehouseId!=to))
            throw Invalid("LEGACY_PROVENANCE","Nguồn native hoặc membership theo dõi lô thay đổi sau xuất; cần đối soát.");
        bool missingOpening=await db.Database.SqlQuery<bool>($"""
            SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.ProductLotSettings cfg WHERE cfg.TrackingEnabled=1
              AND EXISTS(SELECT 1 FROM dbo.StockTransferDetails n WHERE n.TransferId={id} AND n.ProductId=cfg.ProductId)
              AND NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns r WHERE r.WarehouseId={to} AND r.ProductId=cfg.ProductId)) THEN 1 ELSE 0 END) AS Value
            """).SingleAsync(ct);
        if(missingOpening)throw Invalid("OPENING","Kho đích/SKU chưa có mốc đầu kỳ; không tự tạo khi lưu nhận.");
        var originRows=await db.Database.SqlQuery<OriginRow>($"""
            SELECT ShipmentItemId,PostingId,TransferId,TransferDetailId,FromWarehouseId,FromLocationId,ToWarehouseId,ToLocationId,ProductId,LotId,Quantity,LotCode,ManufactureDate,ExpiryDate,IsVerified
            FROM dbo.TransferLotPostingLines WHERE PostingId={shipment.PostingId}
            """).ToArrayAsync(ct);
        bool ledgerDrift=await db.Database.SqlQuery<bool>($"""
            SELECT CONVERT(bit,CASE WHEN EXISTS(
             SELECT l.TransferDetailId,l.ProductId,l.LotId,l.FromLocationId,l.ToLocationId,l.Quantity,l.SourceBalanceVersion,CONVERT(varbinary(max),l.LotCode),l.ManufactureDate,l.ExpiryDate,l.IsVerified,l.SourceReceivedAt,l.IsOpeningCohort
              FROM dbo.TransferLotPostingLines l WHERE l.PostingId={shipment.PostingId}
             EXCEPT SELECT a.TransferDetailId,a.ProductId,a.LotId,a.FromLocationId,a.ToLocationId,a.Quantity,a.ExpectedBalanceVersion,CONVERT(varbinary(max),a.LotCode),a.ManufactureDate,a.ExpiryDate,a.IsVerified,a.SourceReceivedAt,a.IsOpeningCohort
              FROM dbo.TransferLotDraftAllocations a WHERE a.RequestId={shipment.DraftRequestId}) THEN 1 ELSE 0 END) AS Value
            """).SingleAsync(ct);
        if(ledgerDrift||originRows.Length!=shipment.AllocationCount||originRows.Length is <1 or >500||originRows.Any(o=>o.TransferId!=id||o.FromWarehouseId!=from||o.ToWarehouseId!=to
            ||!frozen.Any(n=>n.IsTracked&&n.TransferDetailId==o.TransferDetailId&&n.ProductId==o.ProductId&&n.FromLocationId==o.FromLocationId&&n.ToLocationId==o.ToLocationId))
            ||frozen.Where(x=>x.IsTracked).Any(n=>originRows.Where(o=>o.TransferDetailId==n.TransferDetailId).Sum(o=>o.Quantity)!=n.Quantity))
            throw Invalid("LEGACY_PROVENANCE","Sổ xuất thiếu hoặc lệch payload nháp nguồn đã chốt.");
        // Every posted native receipt, including an untracked-only receipt, needs a complete matching audit header.
        bool badHistory=await db.Database.SqlQuery<bool>($"""
            SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.StockPostings p JOIN dbo.TransferReceipts r ON r.TransferReceiptId=p.TransferReceiptId
             LEFT JOIN dbo.TransferLotReceivePostings a ON a.PostingId=p.PostingId
             LEFT JOIN dbo.TransferLotReceiveDrafts d ON d.RequestId=a.DraftRequestId
             WHERE r.TransferId={id} AND(a.PostingId IS NULL OR a.TransferReceiptId<>r.TransferReceiptId OR a.TransferId<>r.TransferId OR a.ShipmentPostingId<>{shipment.PostingId}
              OR a.FromWarehouseId<>{from} OR a.ToWarehouseId<>{to} OR d.RequestId IS NULL OR d.TransferId<>r.TransferId OR d.EmployeeId<>p.PostedBy OR p.RequestId<>d.RequestId
              OR a.WarehouseDate<>d.PlannedWarehouseDate OR EXISTS(SELECT a.LossConfirmedByEmployeeId EXCEPT SELECT d.LossAuthorizedByEmployeeId)
              OR EXISTS(SELECT r.Note EXCEPT SELECT d.Note)
              OR(a.LossConfirmedByEmployeeId IS NULL AND EXISTS(SELECT 1 FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=r.TransferReceiptId AND rd.LostQuantity>0))
              OR(a.LossConfirmedByEmployeeId IS NOT NULL AND(a.LossConfirmedByEmployeeId<>p.PostedBy OR NOT EXISTS(SELECT 1 FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=r.TransferReceiptId AND rd.LostQuantity>0)))
              OR d.NativeInputCount<>(SELECT COUNT(*) FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=r.TransferReceiptId)
              OR d.LotInputCount<>(SELECT COUNT(*) FROM dbo.TransferLotReceivePostingLines l WHERE l.PostingId=p.PostingId)
              OR EXISTS(SELECT 1 FROM dbo.TransferLotReceivePostingLines l JOIN dbo.TransferLotPostingLines source ON source.ShipmentItemId=l.ShipmentItemId
               WHERE l.PostingId=p.PostingId AND(l.WarehouseId<>{to} OR l.LocationId<>source.ToLocationId OR l.TransferId<>{id} OR source.PostingId<>{shipment.PostingId}))
              OR EXISTS(SELECT rd.TransferDetailId,rd.Quantity,rd.LostQuantity FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=r.TransferReceiptId
               EXCEPT SELECT n.TransferDetailId,n.Quantity,n.LostQuantity FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=d.RequestId AND n.IsSelected=1)
              OR EXISTS(SELECT l.ShipmentItemId,l.Quantity,l.LostQuantity FROM dbo.TransferLotReceivePostingLines l WHERE l.PostingId=p.PostingId
               EXCEPT SELECT f.ShipmentItemId,f.Quantity,f.LostQuantity FROM dbo.TransferLotReceiveDraftOrigins f WHERE f.RequestId=d.RequestId AND f.Quantity+f.LostQuantity>0))) THEN 1 ELSE 0 END) AS Value
            """).SingleAsync(ct);
        if(badHistory)throw Invalid("LEGACY_PROVENANCE","Có đợt nhận native thiếu/lệch audit lô hoặc dữ liệu cũ chưa rõ nguồn; không nhận tiếp.");
        var history=await db.Database.SqlQuery<HistoryRow>($"""
            SELECT p.PostingId,p.RequestId,r.TransferReceiptId,rd.TransferDetailId,rd.Quantity,rd.LostQuantity,p.PostedBy AS EmployeeId,p.PostedAt,r.Note
            FROM dbo.StockPostings p JOIN dbo.TransferReceipts r ON r.TransferReceiptId=p.TransferReceiptId JOIN dbo.TransferReceiptDetails rd ON rd.TransferReceiptId=r.TransferReceiptId
            WHERE r.TransferId={id}
            """).ToArrayAsync(ct);
        var settlementRows=await db.Database.SqlQuery<SettlementRow>($"""
            SELECT l.PostingId,l.TransferReceiptId,l.TransferId,l.TransferDetailId,l.ShipmentItemId,l.ProductId,l.LotId,l.Quantity,l.LostQuantity,
             p.PostedBy AS EmployeeId,p.PostedAt AS RecordedAtUtc,l.ArrivalAtUtc,l.LossConfirmedByEmployeeId,r.Note
            FROM dbo.TransferLotReceivePostingLines l JOIN dbo.StockPostings p ON p.PostingId=l.PostingId AND p.TransferReceiptId=l.TransferReceiptId
             JOIN dbo.TransferReceipts r ON r.TransferReceiptId=l.TransferReceiptId AND r.TransferId=l.TransferId WHERE l.TransferId={id}
            """).ToArrayAsync(ct);
        var progress=await db.Database.SqlQuery<TransferLotNativeProgress>($"SELECT TransferDetailId,Received,Lost,Pending FROM dbo.TransferLineProgress WHERE TransferId={id}").ToArrayAsync(ct);
        if(progress.Length!=details.Length||progress.Any(p=>!details.Any(n=>n.TransferDetailId==p.TransferDetailId&&n.Quantity==p.Received+p.Lost+p.Pending)
            ||p.Received!=history.Where(x=>x.TransferDetailId==p.TransferDetailId).Sum(x=>x.Quantity)||p.Lost!=history.Where(x=>x.TransferDetailId==p.TransferDetailId).Sum(x=>x.LostQuantity)
            ||frozen.Any(n=>n.TransferDetailId==p.TransferDetailId&&n.IsTracked)&&(p.Received!=settlementRows.Where(x=>x.TransferDetailId==p.TransferDetailId).Sum(x=>x.Quantity)
                ||p.Lost!=settlementRows.Where(x=>x.TransferDetailId==p.TransferDetailId).Sum(x=>x.LostQuantity))))
            throw Invalid("LEGACY_PROVENANCE","Tiến độ lô/native không khớp riêng lượng nhận và mất của từng dòng.");
        if(settlementRows.Any(x=>x.Quantity>0?x.ArrivalAtUtc!=x.RecordedAtUtc:x.ArrivalAtUtc is not null))throw Invalid("SETTLEMENT_AUDIT","Tuổi nhận phải là thời điểm nhận thật; mất hàng không tạo tuổi kho.");
        var stock=await db.Stock.AsNoTracking().Where(x=>x.WarehouseId==to&&tracked.Contains(x.ProductId)).OrderBy(x=>x.ProductId).ThenBy(x=>x.LocationId).ToArrayAsync(ct);
        bool drift=await db.Database.SqlQuery<bool>($"""
            SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.Stock s WHERE s.WarehouseId={to}
             AND EXISTS(SELECT 1 FROM dbo.TransferLotDraftProducts p WHERE p.RequestId={shipment.DraftRequestId} AND p.ProductId=s.ProductId)
             AND s.Quantity<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),b.Quantity)) FROM dbo.StockLotBalances b WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId),0))
             OR EXISTS(SELECT 1 FROM dbo.StockLotBalances b WHERE b.WarehouseId={to}
              AND EXISTS(SELECT 1 FROM dbo.TransferLotDraftProducts p WHERE p.RequestId={shipment.DraftRequestId} AND p.ProductId=b.ProductId)
              AND NOT EXISTS(SELECT 1 FROM dbo.Stock s WHERE s.WarehouseId=b.WarehouseId AND s.LocationId=b.LocationId AND s.ProductId=b.ProductId)) THEN 1 ELSE 0 END) AS Value
            """).SingleAsync(ct);
        if(drift)throw Invalid("RECONCILIATION","Toàn bộ tồn tổng/lô của SKU tại kho đích chưa khớp, kể cả ô không chọn.");
        var locationIds=details.SelectMany(x=>new[]{x.FromLocationId,x.ToLocationId}).Concat(stock.Select(x=>x.LocationId)).Distinct().ToArray();
        var places=await db.WarehouseLocations.AsNoTracking().Where(x=>locationIds.Contains(x.LocationId)).OrderBy(x=>x.LocationId)
            .Select(x=>new TransferLotLocation(x.LocationId,x.WarehouseId,x.IsQuarantine,x.IsActive)).ToArrayAsync(ct);
        var lines=details.Select(x=>new TransferLotLine(x.TransferDetailId,id,x.ProductId,from,x.FromLocationId,to,x.ToLocationId,x.Quantity,tracked.Contains(x.ProductId),states.Single(p=>p.ProductId==x.ProductId).IsActive)).ToArray();
        var current=await db.Database.SqlQuery<LotReceiptIdentity>($"""
            SELECT lot.LotId,lot.ProductId,lot.LotCode,lot.ManufactureDate,lot.ExpiryDate,lot.IsVerified FROM dbo.InventoryLots lot
            WHERE EXISTS(SELECT 1 FROM dbo.TransferLotPostingLines s WHERE s.PostingId={shipment.PostingId} AND s.ProductId=lot.ProductId AND s.LotId=lot.LotId)
             OR EXISTS(SELECT 1 FROM dbo.StockLotBalances b WHERE b.WarehouseId={to} AND b.ProductId=lot.ProductId AND b.LotId=lot.LotId
              AND EXISTS(SELECT 1 FROM dbo.TransferLotDraftProducts p WHERE p.RequestId={shipment.DraftRequestId} AND p.ProductId=b.ProductId))
            """).ToArrayAsync(ct);
        var origins=originRows.OrderBy(x=>x.ShipmentItemId).Select(x=>new TransferLotOrigin(x.ShipmentItemId,x.PostingId,x.TransferId,x.TransferDetailId,x.FromWarehouseId,x.FromLocationId,
            x.ToWarehouseId,x.ToLocationId,new(x.LotId,x.ProductId,x.LotCode,x.ManufactureDate,x.ExpiryDate,x.IsVerified),x.Quantity)).ToArray();
        if(origins.Any(o=>!current.Contains(o.Lot)))throw Invalid("LOT_METADATA","Metadata/xác minh hiện tại khác lô đã xuất; dừng để quản lý đối soát.");
        var physical=await db.Database.SqlQuery<PhysicalRow>($"""
            SELECT b.ProductId,b.LocationId,b.LotId,b.Quantity,CONVERT(varchar(16),CONVERT(binary(8),b.Version),2) AS BalanceVersion,age.ReceivedAt,age.HasOpeningCohort,
             CONVERT(bit,CASE WHEN p.IsActive=1 AND w.IsActive=1 AND loc.IsActive=1 THEN 1 ELSE 0 END) AS IsActive
            FROM dbo.StockLotBalances b JOIN dbo.Products p ON p.ProductId=b.ProductId JOIN dbo.Warehouses w ON w.WarehouseId=b.WarehouseId
             JOIN dbo.WarehouseLocations loc ON loc.LocationId=b.LocationId AND loc.WarehouseId=b.WarehouseId
             LEFT JOIN dbo.LotWarehouseAges age ON age.WarehouseId=b.WarehouseId AND age.ProductId=b.ProductId AND age.LotId=b.LotId
            WHERE b.WarehouseId={to} AND EXISTS(SELECT 1 FROM dbo.TransferLotDraftProducts p WHERE p.RequestId={shipment.DraftRequestId} AND p.ProductId=b.ProductId)
            """).ToArrayAsync(ct);
        var byLot=current.ToDictionary(x=>x.LotId);
        var balances=physical.OrderBy(x=>x.ProductId).ThenBy(x=>x.LocationId).ThenBy(x=>x.LotId).Select(x=>new TransferLotBalance(byLot[x.LotId],to,x.LocationId,x.Quantity,x.BalanceVersion,
            x.ReceivedAt is DateTime at?Utc(at):null,x.HasOpeningCohort??false,x.IsActive)).ToArray();
        var warehouses=await db.Warehouses.AsNoTracking().Where(x=>x.WarehouseId==from||x.WarehouseId==to).Select(x=>new{x.WarehouseId,x.IsActive}).ToArrayAsync(ct);
        if(warehouses.Length!=2||places.Length!=locationIds.Length)throw Invalid("SOURCE","Thiếu kho/ô trong snapshot nhận đầy đủ.");
        var document=new TransferLotDocument(id,from,to,transfer.Status,warehouses.Single(x=>x.WarehouseId==from).IsActive,warehouses.Single(x=>x.WarehouseId==to).IsActive);
        var policy=await db.Database.SqlQuery<PolicyRow>($"SELECT WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,PolicyEvidence,Version FROM dbo.WarehouseLotPolicies WHERE WarehouseId={to}").SingleOrDefaultAsync(ct)
            ??throw Invalid("POLICY","Thiếu chính sách kho đích đã xác nhận.");
        var rule=new WarehouseLotPolicy(to,policy.WindowsTimeZoneId,policy.ExpiryDayInclusive,policy.OpeningCohortFifoAllowed,policy.PolicyApproved,policy.PolicyEvidence);
        var now=Utc(await db.Database.SqlQuery<DateTime>($"SELECT SYSUTCDATETIME() AS Value").SingleAsync(ct));DateOnly day;
        try{day=WarehouseLotClock.LocalDate(now,rule);}catch(Exception e)when(e is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException){throw Invalid("POLICY","Policy/múi giờ kho đích chưa hợp lệ.");}
        var sqlDay=await db.Database.SqlQuery<DateOnly?>($"SELECT CONVERT(date,{now.UtcDateTime} AT TIME ZONE 'UTC' AT TIME ZONE z.name) AS Value FROM sys.time_zone_info z WHERE z.name={policy.WindowsTimeZoneId}").SingleOrDefaultAsync(ct);
        if(sqlDay!=day)throw Invalid("POLICY","Ngày SQL/.NET của kho đích không khớp.");
        int revision=await db.Database.SqlQuery<int>($"SELECT ISNULL(MAX(Revision),0) AS Value FROM dbo.TransferLotReceiveDrafts WHERE TransferId={id}").SingleAsync(ct);
        var shipped=new TransferLotShipment(shipment.PostingId,id,from,to,shipment.PostedBy,Utc(shipment.PostedAt));
        var settlements=settlementRows.OrderBy(x=>x.PostingId).ThenBy(x=>x.ShipmentItemId).Select(x=>new TransferLotSettlement(x.PostingId,x.TransferReceiptId,id,x.TransferDetailId,x.ShipmentItemId,x.ProductId,x.LotId,
            x.Quantity,x.LostQuantity,x.EmployeeId,Utc(x.RecordedAtUtc),x.LossConfirmedByEmployeeId,x.Note)).ToArray();
        string source=DraftVersion.For("TRANSFER_LOT_RECEIVE_SOURCE_V1",transfer,shipment,frozen.OrderBy(x=>x.TransferDetailId),origins,progress.OrderBy(x=>x.TransferDetailId),
            history.OrderBy(x=>x.PostingId).ThenBy(x=>x.TransferDetailId),settlements,stock,physical.OrderBy(x=>x.ProductId).ThenBy(x=>x.LocationId).ThenBy(x=>x.LotId),places,products,current.OrderBy(x=>x.LotId),warehouses.OrderBy(x=>x.WarehouseId),states.OrderBy(x=>x.ProductId));
        return new(source,Convert.ToHexString(policy.Version),revision,day,now,rule,document,shipped,Array.AsReadOnly(lines),Array.AsReadOnly(places),Array.AsReadOnly(origins),Array.AsReadOnly(settlements),
            Array.AsReadOnly(progress.OrderBy(x=>x.TransferDetailId).ToArray()),Array.AsReadOnly(current.OrderBy(x=>x.LotId).ToArray()),Array.AsReadOnly(balances),Array.AsReadOnly(products),authority);
    }
    private static DateTimeOffset Utc(DateTime value)=>new(DateTime.SpecifyKind(value,DateTimeKind.Utc));
}
