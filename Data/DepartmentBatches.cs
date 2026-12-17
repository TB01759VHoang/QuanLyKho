using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed partial class DepartmentRequestService
{
    private bool? batchReady;
    private async Task<bool> HasBatchesAsync(CancellationToken ct)=> batchReady??=
        await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.PostDepartmentBatchItem','P') IS NOT NULL").AnyAsync(ct);

    private async Task QueueAsync(int id,CancellationToken ct)
    {
        if(await HasBatchesAsync(ct))await db.Database.ExecuteSqlInterpolatedAsync($"EXEC dbo.SyncDepartmentQueue {id}",ct);
    }

    private async Task<Actor> IssuerAsync(ClaimsPrincipal user,int warehouse,CancellationToken ct)
    {
        if(!await CanPickAsync(user,warehouse,ct)
            || !await db.Warehouses.AnyAsync(w=>w.WarehouseId==warehouse&&w.IsActive,ct))throw new UnauthorizedAccessException();
        return await ActorAsync(user,ct);
    }

    private static string Hash(DepartmentPlan plan)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(plan))));
    private async Task LockStockAsync(CancellationToken ct)=>await db.Database.ExecuteSqlRawAsync("""
        DECLARE @lock int;
        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 53200,'Stock busy.',1;
        """,ct);

    private async Task<DepartmentPlan> PlanAsync(int warehouse,string policy,CancellationToken ct,HashSet<int>? cutoff=null)
    {
        var lines=await db.Database.SqlQuery<BatchLine>($"""
            SELECT r.RequestId,r.RequestCode Code,d.DepartmentName Department,u.UserName Receiver,
              CONVERT(varchar(16),r.Version,2) Version,l.LineId,p.ProductId,CONCAT(p.ProductCode,N' · ',p.ProductName) Product,
              COALESCE(snap.UnitName,un.UnitName) Unit,l.Quantity Requested,COALESCE(done.Qty,0) Issued,
              COALESCE(sent.EventId,CONVERT(bigint,0)) SentEvent,COALESCE(sent.CreatedAt,r.CreatedAt) SentAt,
              CASE WHEN urgent.UntilUtc>SYSUTCDATETIME() THEN urgent.Reason END UrgentReason,CONVERT(bit,1-p.IsActive) Inactive
            FROM dbo.DepartmentRequests r JOIN dbo.Departments d ON d.DepartmentId=r.DepartmentId
            JOIN dbo.Users u ON u.UserId=r.CreatedByUserId JOIN dbo.DepartmentRequestLines l ON l.RequestId=r.RequestId
            JOIN dbo.Products p ON p.ProductId=l.ProductId JOIN dbo.Units un ON un.UnitId=p.UnitId
            LEFT JOIN dbo.DepartmentLineUnits snap ON snap.LineId=l.LineId
            OUTER APPLY(SELECT TOP(1) e.EventId,e.CreatedAt FROM dbo.DepartmentRequestEvents e
                WHERE e.RequestId=r.RequestId AND e.Action IN ('SUBMIT','SUBMITTED') ORDER BY e.EventId) sent
            OUTER APPLY(SELECT TOP(1) a.Reason,a.UntilUtc FROM dbo.DepartmentPriorities a
                WHERE a.RequestId=r.RequestId ORDER BY a.PriorityId DESC) urgent
            OUTER APPLY(SELECT SUM(i.Quantity) Qty FROM dbo.DepartmentIssueLines i JOIN dbo.StockPostings s
                ON s.DepartmentIssueId=i.IssueId WHERE i.RequestLineId=l.LineId) done
            WHERE r.WarehouseId={warehouse} AND r.Status IN ('APPROVED','PARTIALLY_ISSUED')
             AND r.DepartmentApprovedByUserId<>r.CreatedByUserId AND r.WarehouseApprovedByUserId<>r.CreatedByUserId
             AND r.DepartmentApprovedByUserId<>r.WarehouseApprovedByUserId
            """).ToArrayAsync(ct);
        if(cutoff!=null)lines=lines.Where(l=>cutoff.Contains(l.RequestId)).ToArray();
        if(lines.Length==0)return new(warehouse,policy,[],[]);
        if(await HasOwnersAsync(ct))
        {
            var receivers=await db.Database.SqlQuery<BatchReceiver>($"""
                SELECT r.RequestId,u.UserName FROM dbo.DepartmentOwners r JOIN dbo.Users u ON u.UserId=r.OwnerId
                WHERE r.OwnerId<>r.CreatedByUserId AND r.Status IN ('APPROVED','PARTIALLY_ISSUED')
                """).ToDictionaryAsync(r=>r.RequestId,r=>r.UserName,ct);
            lines=lines.Select(l=>receivers.TryGetValue(l.RequestId,out var name)?l with{Receiver=name}:l).ToArray();
        }
        var bins=await db.Database.SqlQuery<PickBin>($"""
            SELECT s.ProductId,s.LocationId,l.LocationCode Code,s.Quantity Stock,a.Available
            FROM dbo.Stock s JOIN dbo.WarehouseLocations l ON l.LocationId=s.LocationId AND l.WarehouseId=s.WarehouseId
            JOIN dbo.SalesAvailability a ON a.WarehouseId=s.WarehouseId AND a.ProductId=s.ProductId
            WHERE s.WarehouseId={warehouse} AND s.Quantity>=1 AND l.IsActive=1 AND l.IsQuarantine=0 AND a.Available>=1
            """).ToArrayAsync(ct);
        if(await HasBinAlertsAsync(ct))
        {
            var alerts=await db.Database.SqlQuery<BinHold>($"SELECT ProductId,LocationId,Quantity FROM dbo.BinDiscrepancies WHERE WarehouseId={warehouse} AND ResolvedAt IS NULL")
                .ToDictionaryAsync(x=>(x.ProductId,x.LocationId),x=>x.Quantity,ct);
            bins=bins.Select(b=>b with {Stock=Math.Max(0,b.Stock-alerts.GetValueOrDefault((b.ProductId,b.LocationId)))}).ToArray();
        }
        var queue=await db.Database.SqlQuery<QueuePart>($"""
            SELECT q.RequestId,q.ProductId,q.SentEventId,q.Quantity FROM dbo.DepartmentQueueParts q
            JOIN dbo.DepartmentRequests r ON r.RequestId=q.RequestId
            WHERE r.WarehouseId={warehouse} AND r.Status IN ('APPROVED','PARTIALLY_ISSUED')
            """).ToArrayAsync(ct);
        var full=await OptionsAsync(ct)?await db.Database.SqlQuery<int>($"""
            SELECT o.RequestId AS Value FROM dbo.DepartmentOptions o JOIN dbo.DepartmentRequests r ON r.RequestId=o.RequestId
            WHERE o.WholeOnly=1 AND r.WarehouseId={warehouse} AND r.Status='APPROVED'
            """).ToListAsync(ct):[];
        return DepartmentAllocator.Build(warehouse,policy,lines,bins,queue,await TrackedProductsAsync(ct),full.ToHashSet());
    }

    private async Task<BatchRecord?> BatchAsync(int warehouse,Guid? id,CancellationToken ct)
    {
        var search=id??Guid.Empty;
        return await db.Database.SqlQuery<BatchRecord>($"""
            SELECT b.BatchId,b.WarehouseId,b.ActorId,u.UserName Owner,b.CreatedAt,b.ExpiresAt,b.PlanJson,b.PlanHash,
                CASE WHEN b.State='PICKING' AND b.ExpiresAt<=SYSUTCDATETIME()
                     THEN CASE WHEN protected.BatchId IS NOT NULL THEN 'RECONCILE' ELSE 'EXPIRED' END ELSE b.State END State
            FROM dbo.DepartmentBatches b JOIN dbo.Users u ON u.UserId=b.ActorId
            LEFT JOIN dbo.DepartmentProtectedBatches protected ON protected.BatchId=b.BatchId
            WHERE b.WarehouseId={warehouse}
            """).Where(b=>search==Guid.Empty?b.State=="PICKING"||b.State=="RECONCILE":b.BatchId==search).SingleOrDefaultAsync(ct);
    }
    public async Task<BatchScreen> ScreenAsync(ClaimsPrincipal user,int? warehouseId,string policy,Guid? batchId,CancellationToken ct)
    {
        if(!Access.Can(user,Access.DepartmentIssue))throw new UnauthorizedAccessException();
        int[] assigned=Access.AssignedWarehouses(user).Union(await AssistsAsync(user,ct)).ToArray();bool admin=user.IsInRole(Access.Admin);
        var warehouses=await db.Warehouses.AsNoTracking().Where(w=>w.IsActive&&(admin||assigned.Contains(w.WarehouseId)))
            .OrderBy(w=>w.WarehouseName).ToArrayAsync(ct);
        bool ready=await HasBatchesAsync(ct);
        if(!ready||warehouses.Length==0)return new(warehouses,null,null,null,ready);
        var id=warehouseId??warehouses[0].WarehouseId;
        await IssuerAsync(user,id,ct);
        var batch=await BatchAsync(id,batchId,ct);
        if(batchId.HasValue&&batch==null)throw new UnauthorizedAccessException();
        if(batch!=null)
        {
            var screen=new BatchScreen(warehouses,JsonSerializer.Deserialize<DepartmentPlan>(batch.PlanJson),batch,null,true);
            return await OptionsAsync(ct)?screen with { CanStage=true,Progress=await PickNotes(batch.BatchId).FirstOrDefaultAsync(ct),
                Pickers=await Pickers(id).ToArrayAsync(ct) }:screen;
        }
        var plan=await PlanAsync(id,policy,ct);
        return new(warehouses,plan,null,Hash(plan),true);
    }

    public async Task<Guid> StartBatchAsync(ClaimsPrincipal user,int warehouseId,string policy,string digest,CancellationToken ct)
    {
        var actor=await IssuerAsync(user,warehouseId,ct);
        if(!await HasBatchesAsync(ct))throw Invalid("Cần cập nhật dữ liệu 032.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockStockAsync(ct);
        var prior=await BatchAsync(warehouseId,null,ct);
        if(prior!=null)
        {
            if(prior.State=="RECONCILE")throw Invalid("Đối chiếu và trả khay đã hết giờ trước khi soạn đợt mới.");
            if(prior.ActorId==actor.UserId&&prior.PlanHash==digest)return prior.BatchId;
            throw Invalid("Kho đã có đợt đang soạn. Xem người phụ trách và giờ hết hạn.");
        }
        var plan=await PlanAsync(warehouseId,policy,ct);
        if(plan.Picks.Length==0||digest!=Hash(plan))throw Invalid("Danh sách hoặc số có thể cấp đã đổi. Kiểm tra lại phân bổ.");
        Guid id=Guid.NewGuid();
        var json=JsonSerializer.Serialize(plan);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DepartmentBatches(BatchId,WarehouseId,ActorId,ExpiresAt,State,PlanJson,PlanHash)
            VALUES({id},{warehouseId},{actor.UserId},DATEADD(minute,30,SYSUTCDATETIME()),'PICKING',{json},{digest});
            DECLARE @keys TABLE(RequestId int PRIMARY KEY,IssueKey uniqueidentifier DEFAULT NEWID());
            INSERT @keys(RequestId) SELECT DISTINCT RequestId FROM OPENJSON({json},'$.Picks') WITH(RequestId int);
            INSERT dbo.DepartmentBatchPicks(BatchId,RequestId,LineId,ProductId,LocationId,Quantity,IssueKey)
            SELECT {id},p.RequestId,p.LineId,p.ProductId,p.LocationId,p.Quantity,k.IssueKey
            FROM OPENJSON({json},'$.Picks') WITH(RequestId int,LineId int,ProductId int,LocationId int,Quantity decimal(18,2)) p
            JOIN @keys k ON k.RequestId=p.RequestId;
            """,ct);
        await tx.CommitAsync(ct);
        return id;
    }

    public async Task FinishBatchAsync(ClaimsPrincipal user,int warehouseId,Guid batchId,bool cancel,CancellationToken ct,bool trayReturned=false)
    {
        var actor=await IssuerAsync(user,warehouseId,ct);
        if(batchId==Guid.Empty||!await HasBatchesAsync(ct))throw Invalid("Không tìm thấy đợt soạn.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockStockAsync(ct);
        var batch=await BatchAsync(warehouseId,batchId,ct);
        if(batch==null||batch.ActorId!=actor.UserId&&!(cancel&&Access.Can(user,Access.DepartmentWarehouseApprove)))
            throw new UnauthorizedAccessException();
        var state=cancel?"CANCELLED":"POSTED";
        if(batch.State==state)return; // safe retry after a lost response
        bool reconcile=batch.State=="RECONCILE";
        if(reconcile && !cancel)throw Invalid("Khay đã hết giờ soạn. Hãy kiểm khay và trả hàng về đúng ô.");
        if(cancel && !trayReturned && (reconcile || await OptionsAsync(ct) && await PickNotes(batchId).AnyAsync(ct)))
            throw Invalid("Kiểm tra khay, trả hàng về đúng ô và xác nhận trước khi bỏ đợt.");
        if(batch.State!="PICKING"&&!reconcile)throw Invalid("Đợt đã kết thúc hoặc hết thời gian giữ hàng. Xem lại trước khi soạn.");
        // Release only this batch's holds inside the transaction. A failed check restores all reservations.
        if(await db.Database.ExecuteSqlInterpolatedAsync($"""
           UPDATE dbo.DepartmentBatches SET State={state},FinishedAt=SYSUTCDATETIME()
           WHERE BatchId={batchId} AND State='PICKING' AND (ExpiresAt>SYSUTCDATETIME() OR {reconcile}=1)
           """,ct)!=1)throw Invalid("Đã hết thời gian giữ hàng.");
        if(!cancel)
        {
            var previous=JsonSerializer.Deserialize<DepartmentPlan>(batch.PlanJson)!;
            var live=await PlanAsync(warehouseId,previous.Policy,ct,previous.Allocations.Select(a=>a.Line.RequestId).ToHashSet());
            if(Hash(live)!=batch.PlanHash)throw Invalid("Phiếu hoặc lượng cấp đã thay đổi. Trả hàng về ô, bỏ đợt và xem lại phân bổ.");
            var keys=await db.Database.SqlQuery<BatchKey>($"""
                SELECT RequestId,LineId,LocationId,IssueKey FROM dbo.DepartmentBatchPicks WHERE BatchId={batchId}
                """).ToArrayAsync(ct);
            foreach(var g in live.Picks.GroupBy(p=>p.RequestId))
            {
                var key=keys.First(k=>k.RequestId==g.Key).IssueKey;
                var items=JsonSerializer.Serialize(g.Select(p=>new{p.LineId,p.LocationId,p.Quantity}));
                await db.Database.ExecuteSqlInterpolatedAsync($"EXEC dbo.PostDepartmentBatchItem {batchId},{key},{g.Key},{actor.UserId},{items}",ct);
            }
        }
        await tx.CommitAsync(ct);
    }
    private sealed record BatchReceiver(int RequestId,string UserName);
    private sealed record BatchKey(int RequestId,int LineId,int LocationId,Guid IssueKey);
    public async Task PriorityAsync(ClaimsPrincipal user,int requestId,string? reason,bool clear,CancellationToken ct)
    {
        var actor=await ActorAsync(user,ct);
        if(!Access.Can(user,Access.DepartmentWarehouseApprove)||!await HasBatchesAsync(ct))throw new UnauthorizedAccessException();
        var r=await db.DepartmentRequests.AsNoTracking().SingleOrDefaultAsync(x=>x.RequestId==requestId,ct);
        if(r==null||!Access.CanAccess(user,r.WarehouseId)||r.CreatedByUserId==actor.UserId||await OwnerAsync(r,ct)==actor.UserId)throw new UnauthorizedAccessException();
        if(r.Status is not ("APPROVED" or "PARTIALLY_ISSUED")||string.IsNullOrWhiteSpace(reason)||reason.Trim().Length>300)
            throw Invalid("Chỉ đổi mức khẩn cho phiếu đã duyệt còn chờ cấp, kèm lý do từ 1 đến 300 ký tự.");
        int hours=clear?0:8;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DepartmentPriorities(RequestId,ActorId,Reason,UntilUtc)
            VALUES({requestId},{actor.UserId},{reason.Trim()},DATEADD(hour,{hours},SYSUTCDATETIME()))
            """,ct);
    }
}
