using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed partial class LotCountDraftService
{
    private sealed record Live(LotCountSnapshot Snapshot,string SourceVersion,string PolicyVersion,DateOnly Day,DateTimeOffset Now,
        DateTime RecountPolicyUpdatedAt,StockCheckDetail[] NativeLines,WarehouseLotPolicy Policy,IReadOnlyDictionary<int,bool> ExpiryRequired);
    private sealed record OperationsRow(bool RecountEnabled,DateTime UpdatedAt);
    private sealed record PolicyRow(int WarehouseId,string WindowsTimeZoneId,bool ExpiryDayInclusive,bool OpeningCohortFifoAllowed,
        bool PolicyApproved,string? PolicyEvidence,byte[] Version);
    private sealed record Physical(int LocationId,int ProductId,int LotId,decimal Quantity,string BalanceVersion,DateOnly? ExpiryDate,
        DateTime? ReceivedAt,bool? HasOpeningCohort,bool IsVerified,bool IsUnknown,bool IsQuarantine,bool IsActive,string LotCode,DateOnly? ManufactureDate);
    private sealed record FrozenItem(int ItemId,int StockCheckDetailId,int LocationId,int ProductId,int? LotId,decimal Quantity,string? BalanceVersion,
        bool? IsVerified,bool? IsUnknown,bool? IsQuarantine,bool? IsActive,DateOnly? ExpiryDate,DateTime? ReceivedAt,bool? IsOpeningCohort,string? LotCode,DateOnly? ManufactureDate);

    private async Task<Live> ReadLiveAsync(StockCheck count,CancellationToken ct)
    {
        int id=count.StockCheckId,warehouse=count.WarehouseId;
        if(count.Status!="COUNTING"||count.ApprovedByEmployeeId.HasValue||count.ReviewedAt.HasValue
            ||await db.StockAdjustments.AnyAsync(x=>x.StockCheckId==id&&x.Status!="REJECTED",ct))
            throw Invalid("DOCUMENT","Cần phiên đang đếm, chưa duyệt hoặc lập điều chỉnh.");
        if(!await db.Warehouses.AnyAsync(x=>x.WarehouseId==warehouse&&x.IsActive,ct))throw Invalid("WAREHOUSE","Kho kiểm kê không hoạt động.");
        var operations=await db.Database.SqlQuery<OperationsRow>($"SELECT RecountEnabled,UpdatedAt FROM dbo.WarehouseOperations WHERE WarehouseId={warehouse}").SingleOrDefaultAsync(ct);
        if(!count.EnforceRecount||operations is null||!operations.RecountEnabled)throw Invalid("POLICY","Kiểm kê lô yêu cầu chính sách hai lần đếm còn hiệu lực.");
        var native=await db.StockCheckDetails.AsNoTracking().Where(x=>x.StockCheckId==id).OrderBy(x=>x.StockCheckDetailId).ToArrayAsync(ct);
        var policies=await db.Database.SqlQuery<LotReceiptPolicy>($"""
            SELECT cfg.ProductId,cfg.ExpiryRequired FROM dbo.ProductLotSettings cfg WHERE cfg.TrackingEnabled=1
            AND(EXISTS(SELECT 1 FROM dbo.StockCheckDetails d WHERE d.StockCheckId={id} AND d.ProductId=cfg.ProductId)
                OR EXISTS(SELECT 1 FROM dbo.Stock s WHERE s.WarehouseId={warehouse} AND s.ProductId=cfg.ProductId))
            """).OrderBy(x=>x.ProductId).ToArrayAsync(ct);
        var ids=policies.Select(x=>x.ProductId).ToArray();var selected=native.Where(x=>ids.Contains(x.ProductId)).ToArray();
        if(selected.Length==0)throw Invalid("SCOPE","Phiếu không có phạm vi SKU đã cấu hình lô trong database thử.");
        int missingOpening=await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM dbo.ProductLotSettings cfg WHERE cfg.TrackingEnabled=1
            AND(EXISTS(SELECT 1 FROM dbo.StockCheckDetails d WHERE d.StockCheckId={id} AND d.ProductId=cfg.ProductId)
                OR EXISTS(SELECT 1 FROM dbo.Stock s WHERE s.WarehouseId={warehouse} AND s.ProductId=cfg.ProductId))
            AND NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns opening WHERE opening.WarehouseId={warehouse} AND opening.ProductId=cfg.ProductId)
            """).SingleAsync(ct);
        if(missingOpening!=0)throw Invalid("OPENING","Phạm vi theo dõi lô chưa có diễn tập/chụp đầu kỳ; dừng để đối soát.");
        if(selected.Any(x=>x.ActualQuantity.HasValue||x.CountedByEmployeeId.HasValue||x.CountedAt.HasValue||!x.SnapshotStockVersion.HasValue))
            throw Invalid("LEGACY","Dòng gốc đã đếm theo tổng hoặc thiếu phiên bản; không tự suy diễn hai lượt theo lô, cần phiên mới.");
        var stocks=await db.Stock.AsNoTracking().Where(x=>x.WarehouseId==warehouse&&ids.Contains(x.ProductId)).ToArrayAsync(ct);
        var byKey=selected.ToDictionary(x=>(x.LocationId,x.ProductId));
        if(stocks.Length!=selected.Length||stocks.Any(x=>!byKey.TryGetValue((x.LocationId,x.ProductId),out var d)||d.WarehouseId!=warehouse
            ||d.SystemQuantity!=x.Quantity||d.SnapshotStockVersion!=x.UpdatedAt))
            throw Invalid("STALE_SOURCE","Tập ô/SKU hoặc tồn đã đổi từ ảnh chụp native; lập phiên kiểm kê mới.");
        var cells=stocks.Select(x=>new LotCountCell(byKey[(x.LocationId,x.ProductId)].StockCheckDetailId,warehouse,x.LocationId,x.ProductId,x.Quantity,x.UpdatedAt)).ToArray();
        var physical=await db.Database.SqlQuery<Physical>($"""
            SELECT b.LocationId,b.ProductId,b.LotId,b.Quantity,CONVERT(varchar(16),CONVERT(binary(8),b.Version),2) AS BalanceVersion,lot.ExpiryDate,
                age.ReceivedAt,age.HasOpeningCohort,lot.IsVerified,CONVERT(bit,CASE WHEN lot.LotCode=N'__UNVERIFIED__' THEN 1 ELSE 0 END) AS IsUnknown,
                loc.IsQuarantine,CONVERT(bit,CASE WHEN loc.IsActive=1 AND product.IsActive=1 AND warehouse.IsActive=1 THEN 1 ELSE 0 END) AS IsActive,lot.LotCode,lot.ManufactureDate
            FROM dbo.StockLotBalances b JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=b.ProductId AND cfg.TrackingEnabled=1
            JOIN dbo.InventoryLots lot ON lot.LotId=b.LotId AND lot.ProductId=b.ProductId
            JOIN dbo.WarehouseLocations loc ON loc.LocationId=b.LocationId AND loc.WarehouseId=b.WarehouseId
            JOIN dbo.Products product ON product.ProductId=b.ProductId JOIN dbo.Warehouses warehouse ON warehouse.WarehouseId=b.WarehouseId
            LEFT JOIN dbo.LotWarehouseAges age ON age.WarehouseId=b.WarehouseId AND age.ProductId=b.ProductId AND age.LotId=b.LotId
            WHERE b.WarehouseId={warehouse}
            """).ToArrayAsync(ct);
        if(physical.Any(x=>!byKey.ContainsKey((x.LocationId,x.ProductId))))throw Invalid("STALE_SOURCE","Số dư lô nằm ngoài tập ô/SKU native; cần đối soát.");
        var balances=physical.Select(x=>new LotCountBalance(byKey[(x.LocationId,x.ProductId)].StockCheckDetailId,x.LotId,warehouse,x.LocationId,x.ProductId,
            x.Quantity,x.BalanceVersion,x.IsVerified,x.IsUnknown,x.IsQuarantine,x.IsActive,x.ExpiryDate,x.ReceivedAt is DateTime at?Utc(at):null,x.HasOpeningCohort??false,x.LotCode,x.ManufactureDate)).ToArray();
        var policy=await db.Database.SqlQuery<PolicyRow>($"SELECT WarehouseId,WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,PolicyEvidence,Version FROM dbo.WarehouseLotPolicies WHERE WarehouseId={warehouse}").SingleOrDefaultAsync(ct)
            ??throw Invalid("POLICY","Cần chính sách kho đã xác nhận và có bằng chứng.");
        var rule=new WarehouseLotPolicy(warehouse,policy.WindowsTimeZoneId,policy.ExpiryDayInclusive,policy.OpeningCohortFifoAllowed,policy.PolicyApproved,policy.PolicyEvidence);
        var utc=await db.Database.SqlQuery<DateTime>($"SELECT SYSUTCDATETIME() AS Value").SingleAsync(ct);var now=Utc(utc);DateOnly day;
        try{day=WarehouseLotClock.LocalDate(now,rule);}
        catch(Exception error)when(error is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {throw Invalid("POLICY","Múi giờ hoặc chính sách kho chưa hợp lệ.");}
        DateOnly? sqlDay=await db.Database.SqlQuery<DateOnly?>($"""
            SELECT CONVERT(date,{utc} AT TIME ZONE 'UTC' AT TIME ZONE z.name) AS Value FROM sys.time_zone_info z WHERE z.name={policy.WindowsTimeZoneId}
            """).SingleOrDefaultAsync(ct);
        if(sqlDay!=day)throw Invalid("POLICY","Ngày kho SQL/.NET không khớp; dừng để kiểm tra.");
        var snapshot=LotCountPlanner.Capture(new(id,warehouse,count.CreatedBy,now,true),cells,balances);
        string source=LotCountDraftRequest.SourceVersion(snapshot,count.CheckDate,operations.UpdatedAt,policies.ToDictionary(x=>x.ProductId,x=>x.ExpiryRequired));
        return new(snapshot,source,Convert.ToHexString(policy.Version),day,now,operations.UpdatedAt,native,rule,policies.ToDictionary(x=>x.ProductId,x=>x.ExpiryRequired));
    }

    private async Task<LotCountSnapshot> ReadSnapshotAsync(SnapshotRow header,CancellationToken ct)
    {
        int id=header.StockCheckId;
        var cells=await db.Database.SqlQuery<LotCountCell>($"""
            SELECT StockCheckDetailId,WarehouseId,LocationId,ProductId,SystemQuantity,StockVersion FROM dbo.LotCountCells WHERE StockCheckId={id}
            """).ToArrayAsync(ct);
        var items=await db.Database.SqlQuery<FrozenItem>($"""
            SELECT ItemId,StockCheckDetailId,LocationId,ProductId,LotId,Quantity,CONVERT(varchar(16),CONVERT(binary(8),BalanceVersion),2) AS BalanceVersion,
                IsVerified,IsUnknown,IsQuarantine,IsActive,ExpiryDate,ReceivedAt,IsOpeningCohort,LotCode,ManufactureDate FROM dbo.LotCountItems WHERE StockCheckId={id}
            """).ToArrayAsync(ct);
        if(header.CellCount!=cells.Length||header.ItemCount!=items.Length||cells.Any(c=>!items.Any(x=>x.StockCheckDetailId==c.StockCheckDetailId))
            ||items.Any(x=>!cells.Any(c=>c.StockCheckDetailId==x.StockCheckDetailId&&c.LocationId==x.LocationId&&c.ProductId==x.ProductId))
            ||items.GroupBy(x=>x.StockCheckDetailId).Any(g=>g.Any(x=>!x.LotId.HasValue)&&g.Count()!=1)
            ||items.Any(x=>x.LotId.HasValue?(x.BalanceVersion is null||x.LotCode is null||!x.IsVerified.HasValue||!x.IsUnknown.HasValue||!x.IsQuarantine.HasValue||!x.IsActive.HasValue||!x.IsOpeningCohort.HasValue)
                :(x.Quantity!=0||x.BalanceVersion is not null||x.IsVerified.HasValue||x.IsUnknown.HasValue||x.IsQuarantine.HasValue||x.IsActive.HasValue
                    ||x.ExpiryDate.HasValue||x.ReceivedAt.HasValue||x.IsOpeningCohort.HasValue||x.LotCode is not null||x.ManufactureDate.HasValue)))
            throw Invalid("AUDIT","Ảnh chụp kiểm kê lưu không đầy đủ hoặc sai cấu trúc.");
        var balances=items.Where(x=>x.LotId.HasValue).Select(x=>new LotCountBalance(x.StockCheckDetailId,x.LotId!.Value,header.WarehouseId,x.LocationId,x.ProductId,
            x.Quantity,x.BalanceVersion!,x.IsVerified!.Value,x.IsUnknown!.Value,x.IsQuarantine!.Value,x.IsActive!.Value,x.ExpiryDate,
            x.ReceivedAt is DateTime at?Utc(at):null,x.IsOpeningCohort!.Value,x.LotCode,x.ManufactureDate)).ToArray();
        return LotCountPlanner.Capture(new(id,header.WarehouseId,header.CreatedByEmployeeId,Utc(header.CapturedAt),true),cells,balances);
    }

    private async Task<RoundState> ReadRoundsAsync(int id,CancellationToken ct)
    {
        int incomplete=await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM dbo.LotCountCommands cmd WHERE cmd.StockCheckId={id} AND cmd.Action IN('F','S')
                AND cmd.ObservationCount<>(SELECT COUNT(*) FROM dbo.LotCountObservations obs WHERE obs.RequestId=cmd.RequestId)
            """).SingleAsync(ct);
        if(incomplete!=0)throw Invalid("AUDIT","Có lượt đếm đã lưu thiếu dòng; dừng để đối soát.");
        int revision=await db.Database.SqlQuery<int>($"SELECT ISNULL(MAX(Revision),0) AS Value FROM dbo.LotCountCommands WHERE StockCheckId={id}").SingleAsync(ct);
        var rows=await db.Database.SqlQuery<Observation>($"""
            SELECT cmd.RequestId,cmd.Action,cmd.StockCheckDetailId,item.LotId,obs.Quantity,cmd.EmployeeId,cmd.RecordedAt,cmd.Revision,cmd.FirstRequestId
            FROM dbo.LotCountCommands cmd JOIN dbo.LotCountObservations obs ON obs.RequestId=cmd.RequestId
            JOIN dbo.LotCountItems item ON item.ItemId=obs.ItemId
            WHERE cmd.StockCheckId={id} AND(cmd.Action='S' OR(cmd.Action='F' AND NOT EXISTS(SELECT 1 FROM dbo.LotCountCommands newer
                WHERE newer.StockCheckId=cmd.StockCheckId AND newer.StockCheckDetailId=cmd.StockCheckDetailId AND newer.Action='F' AND newer.Revision>cmd.Revision)))
            """).ToArrayAsync(ct);
        return new(revision,rows);
    }

    private static (IReadOnlyList<LotCountFirst>,IReadOnlyList<LotCountSecond>) Observations(RoundState state)
    {
        var first=state.Rows.Where(x=>x.Action=="F").OrderBy(x=>x.StockCheckDetailId).ThenBy(x=>x.LotId).ToArray();
        var byKey=first.ToDictionary(x=>(x.StockCheckDetailId,x.LotId));var second=new List<LotCountSecond>();
        foreach(var row in state.Rows.Where(x=>x.Action=="S").OrderBy(x=>x.StockCheckDetailId).ThenBy(x=>x.LotId))
        {
            if(!byKey.TryGetValue((row.StockCheckDetailId,row.LotId),out var original)||row.FirstRequestId!=original.RequestId)
                throw Invalid("AUDIT","Lần đếm lại không tham chiếu đúng lượt đầu bất biến.");
            second.Add(new(row.StockCheckDetailId,row.LotId,row.Quantity,row.EmployeeId,Utc(row.RecordedAt),original.Quantity,original.EmployeeId,Utc(original.RecordedAt)));
        }
        return(Array.AsReadOnly(first.Select(x=>new LotCountFirst(x.StockCheckDetailId,x.LotId,x.Quantity,x.EmployeeId,Utc(x.RecordedAt))).ToArray()),second.AsReadOnly());
    }
}
