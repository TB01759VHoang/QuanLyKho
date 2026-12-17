using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record LotCountApprovalPreview(string SourceVersion,string ReviewVersion,string PolicyVersion,int RoundRevision,
    DateOnly WarehouseDate,DateTimeOffset SnapshotAtUtc,LotCountApprovalPlan Plan);

public sealed partial class LotCountDraftService
{
    private sealed record ApprovalSaved(Guid RequestId,int StockCheckId,int ReviewerEmployeeId,int RoundRevision,int? AdjustmentId,
        bool NeedsPosting,string RequestHash,int NativeCellCount,int LotItemCount);
    private sealed record HoldRow(int ProductId,decimal Quantity);
    private sealed record ApprovalItem(int ItemId,int StockCheckDetailId,int? LotId);
    private sealed record ApprovalContext(LotCountApprovalPlan Plan,string ReviewVersion,RoundState Rounds);

    public async Task<LotCountApprovalPreview> PreviewApprovalAsync(ClaimsPrincipal user,int countId,CancellationToken ct)
    {
        int employee=ValidateAccess(user,Access.ApproveCount);
        if(countId<=0)throw Invalid("REQUEST","Phiếu kiểm kê không hợp lệ.");
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(ct);var count=await CountAsync(user,countId,employee,ct);var live=await ReadLiveAsync(count,ct);
        var context=await ApprovalContextAsync(count,employee,live,ct);
        await tr.CommitAsync(ct);
        return new(live.SourceVersion,context.ReviewVersion,live.PolicyVersion,context.Rounds.Revision,live.Day,live.Now,context.Plan);
    }

    public async Task<LotCountApprovalResult> ApproveAsync(ClaimsPrincipal user,Guid requestId,int countId,int expectedRoundRevision,
        string expectedSourceVersion,string expectedReviewVersion,string expectedPolicyVersion,DateOnly expectedWarehouseDate,string reason,CancellationToken ct)
    {
        int employee=ValidateAccess(user,Access.ApproveCount);
        if(requestId==Guid.Empty)throw Invalid("REQUEST","Thiếu mã yêu cầu duyệt kiểm kê.");
        string hash=LotCountApprovalRequest.Hash(countId,expectedRoundRevision,expectedSourceVersion,expectedReviewVersion,expectedPolicyVersion,expectedWarehouseDate,reason);
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(ct);var count=await CountAsync(user,countId,employee,ct);
        var saved=await db.Database.SqlQuery<ApprovalSaved>($"""
            SELECT RequestId,StockCheckId,ReviewerEmployeeId,RoundRevision,AdjustmentId,NeedsPosting,RequestHash,NativeCellCount,LotItemCount
            FROM dbo.LotCountApprovals WHERE RequestId={requestId}
            """).SingleOrDefaultAsync(ct);
        if(saved is not null)
        {
            if(saved.StockCheckId!=countId||saved.ReviewerEmployeeId!=employee||saved.RequestHash!=hash)
                throw Invalid("REQUEST_REUSE","Mã duyệt đã dùng cho nhân viên hoặc intent khác.");
            await VerifyApprovalReceiptAsync(saved,ct);await tr.CommitAsync(ct);
            return new(requestId,saved.RoundRevision,saved.AdjustmentId,!saved.NeedsPosting,true);
        }
        if(await db.Database.SqlQuery<int>($"SELECT StockCheckId AS Value FROM dbo.LotCountApprovals WHERE StockCheckId={countId}").AnyAsync(ct))
            throw Invalid("APPROVAL_EXISTS","Phiên đã có phê duyệt bất biến; không tạo lại bằng request mới.");
        var live=await ReadLiveAsync(count,ct);Expected(live,expectedSourceVersion,expectedPolicyVersion,expectedWarehouseDate);
        var context=await ApprovalContextAsync(count,employee,live,ct);
        if(context.Rounds.Revision!=expectedRoundRevision)throw Invalid("STALE_REVISION","Các lượt đếm đã đổi; tải lại bản duyệt.");
        if(!string.Equals(context.ReviewVersion,expectedReviewVersion,StringComparison.OrdinalIgnoreCase))
            throw Invalid("STALE_REVIEW","Nguồn duyệt, giữ hàng hoặc audit đã đổi; cần duyệt lại dữ liệu hiện tại.");
        var plan=context.Plan;int? adjustment=null;DateTime utc=live.Now.UtcDateTime;
        if(plan.RequiresPosting)
        {
            string code=await new CodeGenerator(db).NextAsync("ADJ",ct);
            var ids=await db.Database.SqlQuery<int>($"""
                DECLARE @ids table(Id int);
                INSERT dbo.StockAdjustments(AdjustmentCode,StockCheckId,WarehouseId,Reason,CreatedBy,CreatedAt,Status)
                    OUTPUT INSERTED.AdjustmentId INTO @ids
                    VALUES({code},{countId},{count.WarehouseId},{reason.Trim()},{employee},{utc},'APPROVED');
                SELECT Id AS Value FROM @ids;
                """).ToArrayAsync(ct);
            if(ids.Length!=1)throw Invalid("AUDIT","Không xác nhận được header điều chỉnh vừa tạo.");
            adjustment=ids[0];
        }
        var items=await db.Database.SqlQuery<ApprovalItem>($"SELECT ItemId,StockCheckDetailId,LotId FROM dbo.LotCountItems WHERE StockCheckId={countId}").ToArrayAsync(ct);
        var first=context.Rounds.Rows.Where(x=>x.Action=="F").ToDictionary(x=>(x.StockCheckDetailId,x.LotId));
        var second=context.Rounds.Rows.Where(x=>x.Action=="S").ToDictionary(x=>(x.StockCheckDetailId,x.LotId));
        string cells=JsonSerializer.Serialize(plan.Cells);
        string products=JsonSerializer.Serialize(live.ExpiryRequired.OrderBy(x=>x.Key).Select(x=>new{ProductId=x.Key,ExpiryRequired=x.Value}));
        string lots=JsonSerializer.Serialize(items.Select(x=>new{x.ItemId,x.StockCheckDetailId,FirstQuantity=first[(x.StockCheckDetailId,x.LotId)].Quantity,
            SecondQuantity=second[(x.StockCheckDetailId,x.LotId)].Quantity,FirstRequestId=first[(x.StockCheckDetailId,x.LotId)].RequestId,
            SecondRequestId=second[(x.StockCheckDetailId,x.LotId)].RequestId}));
        byte[] policy=Convert.FromHexString(live.PolicyVersion);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.LotCountApprovals(RequestId,StockCheckId,WarehouseId,RoundRevision,SourceVersion,ReviewVersion,PolicyVersion,WarehouseDate,RequestHash,
                ReviewerEmployeeId,ReviewedAt,Reason,AdjustmentId,NeedsPosting,NativeCellCount,LotItemCount,NativeDeltaCount,LotDeltaCount)
            VALUES({requestId},{countId},{count.WarehouseId},{context.Rounds.Revision},{live.SourceVersion},{context.ReviewVersion},{policy},{live.Day},{hash},
                {employee},{utc},{reason.Trim()},{adjustment},{plan.RequiresPosting},{plan.Cells.Count},{items.Length},{plan.NativeDeltaCount},{plan.Lots.Deltas.Count});
            INSERT dbo.LotCountApprovedProducts(RequestId,StockCheckId,WarehouseId,ProductId,ExpiryRequired)
            SELECT {requestId},{countId},{count.WarehouseId},ProductId,ExpiryRequired FROM OPENJSON({products}) WITH(ProductId int,ExpiryRequired bit);
            INSERT dbo.LotCountApprovedCells(RequestId,StockCheckId,WarehouseId,StockCheckDetailId,LocationId,ProductId,IsTracked,SystemQuantity,FirstQuantity,SecondQuantity,
                FirstEmployeeId,FirstRecordedAt,SecondEmployeeId,SecondRecordedAt,StockVersion)
            SELECT {requestId},{countId},WarehouseId,StockCheckDetailId,LocationId,ProductId,IsTracked,SystemQuantity,FirstQuantity,SecondQuantity,
                FirstEmployeeId,FirstRecordedAt,SecondEmployeeId,SecondRecordedAt,StockVersion
            FROM OPENJSON({cells}) WITH(WarehouseId int,StockCheckDetailId int,LocationId int,ProductId int,IsTracked bit,SystemQuantity decimal(18,2),FirstQuantity decimal(18,2),SecondQuantity decimal(18,2),
                FirstEmployeeId int,FirstRecordedAt datetime2,SecondEmployeeId int,SecondRecordedAt datetime2,StockVersion datetime2);
            INSERT dbo.LotCountApprovedLots(RequestId,StockCheckId,StockCheckDetailId,ItemId,FirstQuantity,SecondQuantity,FirstRequestId,SecondRequestId)
            SELECT {requestId},{countId},StockCheckDetailId,ItemId,FirstQuantity,SecondQuantity,FirstRequestId,SecondRequestId FROM OPENJSON({lots})
                WITH(StockCheckDetailId int,ItemId int,FirstQuantity decimal(18,2),SecondQuantity decimal(18,2),FirstRequestId uniqueidentifier,SecondRequestId uniqueidentifier);
            INSERT dbo.StockCheckRecounts(StockCheckDetailId,FirstQuantity,Quantity,EmployeeId,RecordedAt)
            SELECT StockCheckDetailId,FirstQuantity,SecondQuantity,SecondEmployeeId,SecondRecordedAt FROM dbo.LotCountApprovedCells
                WHERE RequestId={requestId} AND IsTracked=1;
            UPDATE d SET ActualQuantity=c.SecondQuantity,CountedByEmployeeId=c.FirstEmployeeId,CountedAt=c.FirstRecordedAt
            FROM dbo.StockCheckDetails d JOIN dbo.LotCountApprovedCells c ON c.StockCheckDetailId=d.StockCheckDetailId AND c.StockCheckId=d.StockCheckId WHERE c.RequestId={requestId};
            INSERT dbo.StockAdjustmentDetails(AdjustmentId,StockCheckId,StockCheckDetailId,WarehouseId,LocationId,ProductId,QuantityChange)
            SELECT {adjustment},{countId},StockCheckDetailId,WarehouseId,LocationId,ProductId,SecondQuantity-SystemQuantity
            FROM dbo.LotCountApprovedCells WHERE RequestId={requestId} AND SecondQuantity<>SystemQuantity;
            UPDATE dbo.StockChecks SET Status=CASE WHEN {plan.RequiresPosting}=1 THEN 'APPROVED' ELSE 'CLOSED' END,ApprovedByEmployeeId={employee},ReviewedAt={utc}
                WHERE StockCheckId={countId} AND Status='COUNTING';
            IF @@ROWCOUNT<>1 THROW 52214,'Native count status changed during approval.',1;
            """,ct);
        var receipt=new ApprovalSaved(requestId,countId,employee,context.Rounds.Revision,adjustment,plan.RequiresPosting,hash,plan.Cells.Count,items.Length);
        await VerifyApprovalReceiptAsync(receipt,ct);await tr.CommitAsync(ct);
        return new(requestId,context.Rounds.Revision,adjustment,!plan.RequiresPosting,false);
    }

    private async Task<ApprovalContext> ApprovalContextAsync(StockCheck count,int employee,Live live,CancellationToken ct)
    {
        int id=count.StockCheckId,warehouse=count.WarehouseId;
        var stored=await SnapshotRowAsync(id,ct)??throw Invalid("CAPTURE_REQUIRED","Cần ảnh chụp và hai lượt đếm theo lô có audit.");
        var snapshot=await ReadSnapshotAsync(stored,ct);EnsureSource(stored,live,snapshot);
        var rounds=await ReadRoundsAsync(id,ct);var (first,second)=Observations(rounds);
        var holds=await db.Database.SqlQuery<HoldRow>($"""
            SELECT line.ProductId,CONVERT(decimal(28,2),SUM(r.Held)) AS Quantity FROM dbo.SalesReservations r
            JOIN dbo.SalesOrderDetails line ON line.SalesOrderDetailId=r.SalesOrderDetailId JOIN dbo.SalesOrders ord ON ord.SalesOrderId=line.SalesOrderId
            WHERE ord.WarehouseId={warehouse} AND EXISTS(SELECT 1 FROM dbo.StockCheckDetails d WHERE d.StockCheckId={id} AND d.ProductId=line.ProductId)
            GROUP BY line.ProductId
            """).OrderBy(x=>x.ProductId).ToArrayAsync(ct);
        var held=live.ExpiryRequired.Keys.ToDictionary(product=>product,product=>holds.SingleOrDefault(x=>x.ProductId==product)?.Quantity??0);
        var lotPlan=LotCountPlanner.Review(snapshot,live.Snapshot.Cells,live.Snapshot.Balances,first,second,employee,live.Policy,live.Now,live.ExpiryRequired,held);
        var ids=live.NativeLines.Select(x=>x.ProductId).Distinct().ToArray();
        var stock=await db.Stock.AsNoTracking().Where(x=>x.WarehouseId==warehouse&&ids.Contains(x.ProductId)).ToDictionaryAsync(x=>(x.LocationId,x.ProductId),ct);
        var native=live.NativeLines.Select(x=>{stock.TryGetValue((x.LocationId,x.ProductId),out var s);return new LotCountNativeState(x.StockCheckDetailId,x.WarehouseId,x.LocationId,x.ProductId,
            live.ExpiryRequired.ContainsKey(x.ProductId),x.SystemQuantity,x.ActualQuantity,x.CountedByEmployeeId,x.CountedAt,x.SnapshotStockVersion,s?.Quantity,s?.UpdatedAt);}).ToArray();
        var recounts=await(from r in db.Set<StockCheckRecount>().AsNoTracking() join d in db.StockCheckDetails on r.StockCheckDetailId equals d.StockCheckDetailId
            where d.StockCheckId==id orderby r.StockCheckDetailId select new LotCountNativeRecount(r.StockCheckDetailId,r.FirstQuantity,r.Quantity,r.EmployeeId,r.RecordedAt)).ToArrayAsync(ct);
        var allGaps=await db.Database.SqlQuery<LotCountNativeGap>($"SELECT ProductId,AfterFirstCount,AfterRecount FROM dbo.WarehouseCountShortages WHERE StockCheckId={id}").ToArrayAsync(ct);
        var gaps=allGaps.Where(x=>!live.ExpiryRequired.ContainsKey(x.ProductId)).OrderBy(x=>x.ProductId).ToArray();
        var plan=LotCountApprovalPlanner.Plan(lotPlan,first,second,native,recounts,gaps,count.CreatedBy,employee,live.Now);
        string version=DraftVersion.For("COUNT_APPROVAL_STATE_V1",employee,live.SourceVersion,live.PolicyVersion,live.Day,rounds.Revision,
            native,recounts,gaps,holds,rounds.Rows.OrderBy(x=>x.StockCheckDetailId).ThenBy(x=>x.Action).ThenBy(x=>x.LotId));
        return new(plan,version,rounds);
    }

    private async Task VerifyApprovalReceiptAsync(ApprovalSaved saved,CancellationToken ct)
    {
        Guid request=saved.RequestId;int id=saved.StockCheckId;
        bool valid=await db.Database.SqlQuery<bool>($"""
            SELECT CONVERT(bit,CASE WHEN
                (SELECT COUNT(*) FROM dbo.LotCountApprovedCells WHERE RequestId={request})={saved.NativeCellCount}
                AND(SELECT COUNT(*) FROM dbo.LotCountApprovedLots WHERE RequestId={request})={saved.LotItemCount}
                AND(SELECT COUNT(*) FROM dbo.StockCheckDetails WHERE StockCheckId={id})={saved.NativeCellCount}
                AND(SELECT COUNT(*) FROM dbo.LotCountApprovedProducts WHERE RequestId={request})=
                    (SELECT COUNT(DISTINCT ProductId) FROM dbo.LotCountApprovedCells WHERE RequestId={request} AND IsTracked=1)
                AND EXISTS(SELECT 1 FROM dbo.StockChecks c JOIN dbo.LotCountApprovals a ON a.StockCheckId=c.StockCheckId
                    WHERE a.RequestId={request} AND c.StockCheckId={id} AND c.ApprovedByEmployeeId=a.ReviewerEmployeeId AND c.ReviewedAt=a.ReviewedAt
                    AND((a.NeedsPosting=0 AND a.AdjustmentId IS NULL AND c.Status='CLOSED') OR(a.NeedsPosting=1 AND EXISTS(
                        SELECT 1 FROM dbo.StockAdjustments adj WHERE adj.AdjustmentId=a.AdjustmentId AND adj.StockCheckId=c.StockCheckId
                        AND adj.WarehouseId=a.WarehouseId AND adj.CreatedBy=a.ReviewerEmployeeId AND adj.CreatedAt=a.ReviewedAt AND adj.Reason=a.Reason
                        AND((adj.Status='APPROVED' AND c.Status='APPROVED') OR(adj.Status='COMPLETED' AND c.Status IN('APPROVED','CLOSED')))))))
                AND NOT EXISTS(SELECT 1 FROM dbo.LotCountApprovedCells a LEFT JOIN dbo.StockCheckDetails d ON d.StockCheckDetailId=a.StockCheckDetailId
                    WHERE a.RequestId={request} AND(d.StockCheckDetailId IS NULL OR d.ActualQuantity<>a.SecondQuantity OR d.ActualQuantity IS NULL
                        OR d.StockCheckId<>a.StockCheckId OR d.WarehouseId<>a.WarehouseId OR d.LocationId<>a.LocationId OR d.ProductId<>a.ProductId
                        OR d.SystemQuantity<>a.SystemQuantity OR d.SnapshotStockVersion IS NULL OR d.SnapshotStockVersion<>a.StockVersion
                        OR d.CountedByEmployeeId<>a.FirstEmployeeId OR d.CountedByEmployeeId IS NULL OR d.CountedAt<>a.FirstRecordedAt OR d.CountedAt IS NULL
                        OR(a.SecondEmployeeId IS NULL AND EXISTS(SELECT 1 FROM dbo.StockCheckRecounts r WHERE r.StockCheckDetailId=a.StockCheckDetailId))
                        OR(a.SecondEmployeeId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.StockCheckRecounts r WHERE r.StockCheckDetailId=a.StockCheckDetailId
                            AND r.FirstQuantity=a.FirstQuantity AND r.Quantity=a.SecondQuantity AND r.EmployeeId=a.SecondEmployeeId AND r.RecordedAt=a.SecondRecordedAt))))
                AND NOT EXISTS(SELECT 1 FROM dbo.LotCountApprovals a WHERE a.RequestId={request} AND a.NeedsPosting=1
                    AND((SELECT COUNT(*) FROM dbo.StockAdjustmentDetails d WHERE d.AdjustmentId=a.AdjustmentId)<>a.NativeDeltaCount
                        OR EXISTS(SELECT 1 FROM dbo.StockAdjustmentDetails d LEFT JOIN dbo.LotCountApprovedCells c
                            ON c.RequestId=a.RequestId AND c.StockCheckDetailId=d.StockCheckDetailId
                            WHERE d.AdjustmentId=a.AdjustmentId AND(c.StockCheckDetailId IS NULL OR d.StockCheckId<>c.StockCheckId OR d.StockCheckId IS NULL
                                OR d.WarehouseId<>c.WarehouseId OR d.LocationId<>c.LocationId OR d.ProductId<>c.ProductId
                                OR d.QuantityChange<>c.SecondQuantity-c.SystemQuantity OR c.SecondQuantity=c.SystemQuantity))))
                THEN 1 ELSE 0 END) AS Value
            """).SingleAsync(ct);
        if(!valid)throw Invalid("AUDIT","Receipt duyệt hoặc cập nhật chứng từ gốc chưa đầy đủ/đã đổi; dừng để đối soát.");
    }
}
