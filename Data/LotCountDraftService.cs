using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record LotCountDraftPreview(string SourceVersion,string PolicyVersion,int Revision,DateOnly WarehouseDate,
    DateTimeOffset SnapshotAtUtc,bool IsCaptured,LotCountSnapshot Snapshot,IReadOnlyList<LotCountFirst> FirstCounts,IReadOnlyList<LotCountSecond> SecondCounts);

/// <summary>Isolated count preparation and approval. Draft methods only save audit; approval also updates native count/adjustment documents. Never writes stock, reservations or postings.</summary>
public sealed partial class LotCountDraftService(WarehouseDbContext db)
{
    private sealed record Saved(int StockCheckId,int EmployeeId,int Revision,string RequestHash,string Action,int ObservationCount);
    private sealed record SnapshotRow(int StockCheckId,int WarehouseId,int CreatedByEmployeeId,DateTime CapturedAt,string SourceVersion,DateOnly CheckDate,DateTime RecountPolicyUpdatedAt,int CellCount,int ItemCount);
    private sealed record ItemKey(int ItemId,int? LotId);
    private sealed record Observation(Guid RequestId,string Action,int StockCheckDetailId,int? LotId,decimal Quantity,
        int EmployeeId,DateTime RecordedAt,int Revision,Guid? FirstRequestId);
    private sealed record RoundState(int Revision,Observation[] Rows);

    public async Task<LotCountDraftPreview> PreviewAsync(ClaimsPrincipal user,int countId,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(countId<=0)throw Invalid("REQUEST","Phiếu kiểm kê không hợp lệ.");
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(ct);var count=await CountAsync(user,countId,employee,ct);var live=await ReadLiveAsync(count,ct);
        var stored=await SnapshotRowAsync(countId,ct);var snapshot=stored is null?live.Snapshot:await ReadSnapshotAsync(stored,ct);
        if(stored is not null)EnsureSource(stored,live,snapshot);
        var state=await ReadRoundsAsync(countId,ct);var (first,second)=Observations(state);
        await tr.CommitAsync(ct);
        return new(live.SourceVersion,live.PolicyVersion,state.Revision,live.Day,live.Now,stored is not null,snapshot,first,second);
    }

    public async Task<LotCountDraftResult> CaptureAsync(ClaimsPrincipal user,Guid requestId,int countId,string expectedSourceVersion,
        string expectedPolicyVersion,DateOnly expectedWarehouseDate,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(requestId==Guid.Empty)throw Invalid("REQUEST","Thiếu mã yêu cầu chụp kiểm kê.");
        string hash=LotCountDraftRequest.CaptureHash(countId,expectedSourceVersion,expectedPolicyVersion,expectedWarehouseDate);
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(ct);var count=await CountAsync(user,countId,employee,ct);
        var replay=await ReplayAsync(requestId,countId,employee,hash,ct);
        if(replay is not null){await tr.CommitAsync(ct);return replay;}
        if(await SnapshotRowAsync(countId,ct) is not null)throw Invalid("CAPTURE_EXISTS","Phiên đã có ảnh chụp; không được chụp lại để bỏ qua thay đổi tồn.");
        var live=await ReadLiveAsync(count,ct);Expected(live,expectedSourceVersion,expectedPolicyVersion,expectedWarehouseDate);
        var snapshot=live.Snapshot;
        string cells=JsonSerializer.Serialize(snapshot.Cells.Select(x=>new{x.StockCheckDetailId,x.LocationId,x.ProductId,x.SystemQuantity,x.StockVersion}));
        var items=new List<object>();var byCell=snapshot.Balances.ToLookup(x=>x.StockCheckDetailId);
        foreach(var cell in snapshot.Cells)
        {
            if(!byCell.Contains(cell.StockCheckDetailId))items.Add(new{cell.StockCheckDetailId,cell.LocationId,cell.ProductId,LotId=(int?)null,Quantity=0m});
            foreach(var row in byCell[cell.StockCheckDetailId])items.Add(new{row.StockCheckDetailId,row.LocationId,row.ProductId,row.LotId,row.Quantity,
                BalanceVersion="0x"+row.BalanceVersion,row.IsVerified,row.IsUnknown,row.IsQuarantine,row.IsActive,row.ExpiryDate,
                ReceivedAt=row.ReceivedAt?.UtcDateTime,row.IsOpeningCohort,row.LotCode,row.ManufactureDate});
        }
        string itemJson=JsonSerializer.Serialize(items);byte[] policy=Convert.FromHexString(live.PolicyVersion);DateTime utc=live.Now.UtcDateTime;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.LotCountCommands(RequestId,StockCheckId,WarehouseId,Action,EmployeeId,ExpectedRevision,Revision,SourceVersion,PolicyVersion,WarehouseDate,RequestHash,RecordedAt,ObservationCount)
            VALUES({requestId},{countId},{count.WarehouseId},'C',{employee},0,0,{live.SourceVersion},{policy},{live.Day},{hash},{utc},0);
            INSERT dbo.LotCountSnapshots(StockCheckId,WarehouseId,CaptureRequestId,CreatedByEmployeeId,CapturedAt,SourceVersion,CheckDate,RecountPolicyUpdatedAt,CellCount,ItemCount)
            VALUES({countId},{count.WarehouseId},{requestId},{count.CreatedBy},{utc},{live.SourceVersion},{count.CheckDate},{live.RecountPolicyUpdatedAt},{snapshot.Cells.Count},{items.Count});
            INSERT dbo.LotCountCells(StockCheckId,WarehouseId,StockCheckDetailId,LocationId,ProductId,SystemQuantity,StockVersion)
            SELECT {countId},{count.WarehouseId},StockCheckDetailId,LocationId,ProductId,SystemQuantity,StockVersion
            FROM OPENJSON({cells}) WITH(StockCheckDetailId int,LocationId int,ProductId int,SystemQuantity decimal(18,2),StockVersion datetime2);
            INSERT dbo.LotCountItems(StockCheckId,StockCheckDetailId,LocationId,ProductId,LotId,Quantity,BalanceVersion,IsVerified,IsUnknown,IsQuarantine,IsActive,ExpiryDate,ReceivedAt,IsOpeningCohort,LotCode,ManufactureDate)
            SELECT {countId},StockCheckDetailId,LocationId,ProductId,LotId,Quantity,CONVERT(binary(8),BalanceVersion,1),IsVerified,IsUnknown,IsQuarantine,IsActive,ExpiryDate,ReceivedAt,IsOpeningCohort,LotCode,ManufactureDate
            FROM OPENJSON({itemJson}) WITH(StockCheckDetailId int,LocationId int,ProductId int,LotId int,Quantity decimal(18,2),BalanceVersion varchar(18),
                IsVerified bit,IsUnknown bit,IsQuarantine bit,IsActive bit,ExpiryDate date,ReceivedAt datetime2,IsOpeningCohort bit,LotCode nvarchar(80),ManufactureDate date);
            """,ct);
        await tr.CommitAsync(ct);return new(requestId,0,false);
    }

    public async Task<LotCountDraftResult> SaveRoundAsync(ClaimsPrincipal user,Guid requestId,int countId,int detailId,LotCountRound round,int expectedRevision,
        string expectedSourceVersion,string expectedPolicyVersion,DateOnly expectedWarehouseDate,IReadOnlyList<LotCountQuantity> inputs,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(requestId==Guid.Empty)throw Invalid("REQUEST","Thiếu mã yêu cầu lưu lượt đếm.");
        ArgumentNullException.ThrowIfNull(inputs);var owned=inputs.ToArray();
        string hash=LotCountDraftRequest.RoundHash(countId,detailId,round,expectedRevision,expectedSourceVersion,expectedPolicyVersion,expectedWarehouseDate,owned);
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(ct);var count=await CountAsync(user,countId,employee,ct);
        var replay=await ReplayAsync(requestId,countId,employee,hash,ct);
        if(replay is not null){await tr.CommitAsync(ct);return replay;}
        var stored=await SnapshotRowAsync(countId,ct)??throw Invalid("CAPTURE_REQUIRED","Cần ảnh chụp mới có audit trước khi đếm lô.");
        var snapshot=await ReadSnapshotAsync(stored,ct);var live=await ReadLiveAsync(count,ct);EnsureSource(stored,live,snapshot);
        Expected(live,expectedSourceVersion,expectedPolicyVersion,expectedWarehouseDate);
        var state=await ReadRoundsAsync(countId,ct);
        if(state.Revision!=expectedRevision)throw Invalid("STALE_REVISION","Phiên kiểm kê đã được người khác cập nhật; tải lại trước khi lưu.");
        var cell=snapshot.Cells.SingleOrDefault(x=>x.StockCheckDetailId==detailId)??throw Invalid("CELL","Ô/SKU ngoài phạm vi kiểm kê lô.");
        var items=await db.Database.SqlQuery<ItemKey>($"SELECT ItemId,LotId FROM dbo.LotCountItems WHERE StockCheckId={countId} AND StockCheckDetailId={detailId}").ToArrayAsync(ct);
        if(items.Length!=owned.Length||!items.Select(x=>x.LotId).Order().SequenceEqual(owned.Select(x=>x.LotId).Order()))
            throw Invalid("ITEMS","Cần đủ đúng các lô của ô kiểm kê, kể cả dòng số không hoặc xác nhận ô rỗng.");
        decimal total=0;
        foreach(var row in owned){total+=row.Quantity;if(!DocumentRules.IsAmount(total))throw Invalid("CELL_PRECISION","Tổng số đếm ô/SKU vượt độ chính xác chứng từ gốc.");}
        Guid? firstRequest=null;
        var previous=state.Rows.Where(x=>x.Action=="F"&&x.StockCheckDetailId==detailId).ToArray();
        if(round==LotCountRound.First)
        {
            if(state.Rows.Any(x=>x.Action=="S")||await RecountsForAsync(countId,ct))throw Invalid("FIRST_FROZEN","Không được sửa lần đầu sau khi đếm lại bắt đầu.");
            if(previous.Any(x=>x.EmployeeId!=employee))throw new UnauthorizedAccessException("Chỉ người đếm đầu tại ô này được sửa số đếm của mình.");
        }
        else
        {
            if(state.Rows.Any(x=>x.Action=="S"&&x.StockCheckDetailId==detailId))throw Invalid("SECOND_EXISTS","Ô đã có biên bản đếm lại bất biến.");
            if(snapshot.Cells.Any(c=>!state.Rows.Any(x=>x.Action=="F"&&x.StockCheckDetailId==c.StockCheckDetailId))
                ||live.NativeLines.Any(x=>!snapshot.Cells.Any(c=>c.StockCheckDetailId==x.StockCheckDetailId)&&!x.ActualQuantity.HasValue))
                throw Invalid("FIRST_INCOMPLETE","Hoàn tất lượt đầu của mọi ô và SKU trước khi đếm lại.");
            if(previous.Length!=items.Length||previous.Select(x=>x.RequestId).Distinct().Count()!=1)throw Invalid("AUDIT","Biên bản lần đầu của ô không đầy đủ.");
            if(previous.Any(x=>x.EmployeeId==employee))throw Invalid("SAME_COUNTER","Người đếm lại phải khác người đếm đầu của ô.");
            if(previous.Any(x=>Utc(x.RecordedAt)>live.Now))throw Invalid("CLOCK","Đồng hồ máy chủ lùi trước lần đếm đầu; cần kiểm tra.");
            firstRequest=previous[0].RequestId;
        }
        int next=checked(expectedRevision+1);string action=round==LotCountRound.First?"F":"S";
        string json=JsonSerializer.Serialize(items.Select(x=>new{x.ItemId,Quantity=owned.Single(q=>q.LotId==x.LotId).Quantity}));
        byte[] policy=Convert.FromHexString(live.PolicyVersion);DateTime utc=live.Now.UtcDateTime;string? firstAction=firstRequest.HasValue?"F":null;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.LotCountCommands(RequestId,StockCheckId,WarehouseId,Action,StockCheckDetailId,LocationId,ProductId,EmployeeId,ExpectedRevision,Revision,
                SourceVersion,PolicyVersion,WarehouseDate,RequestHash,RecordedAt,ObservationCount,FirstRequestId,FirstAction)
            VALUES({requestId},{countId},{count.WarehouseId},{action},{detailId},{cell.LocationId},{cell.ProductId},{employee},{expectedRevision},{next},
                {live.SourceVersion},{policy},{live.Day},{hash},{utc},{items.Length},{firstRequest},{firstAction});
            INSERT dbo.LotCountObservations(RequestId,StockCheckId,StockCheckDetailId,ItemId,Quantity)
            SELECT {requestId},{countId},{detailId},ItemId,Quantity FROM OPENJSON({json}) WITH(ItemId int,Quantity decimal(18,2));
            """,ct);
        await tr.CommitAsync(ct);return new(requestId,next,false);
    }

    private int ValidateAccess(ClaimsPrincipal user,string permission=Access.Count)
    {
        ArgumentNullException.ThrowIfNull(user);
        if(user.Identity?.IsAuthenticated!=true||!Access.Can(user,Access.WarehouseRead)||!Access.Can(user,permission)
            ||!int.TryParse(user.FindFirst(Access.EmployeeClaim)?.Value,out int employee)||employee<=0)
            throw new UnauthorizedAccessException("Cần quyền xem kho, quyền thao tác kiểm kê tương ứng và nhân viên hợp lệ.");
        if(!db.Database.GetDbConnection().Database.StartsWith("QuanLyKho_Integration_Lots_",StringComparison.Ordinal))
            throw new InvalidOperationException("Kiểm kê lô hiện chỉ mở trong database diễn tập lô riêng.");
        if(db.Database.CurrentTransaction is not null)throw new InvalidOperationException("Adapter kiểm kê cần transaction riêng.");
        return employee;
    }
    private Task LockAsync(CancellationToken ct)=>db.Database.ExecuteSqlRawAsync("""
        DECLARE @lock int;EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 52102,'Cannot lock lot count preparation.',1;
        """,ct);
    private async Task<StockCheck> CountAsync(ClaimsPrincipal user,int id,int employee,CancellationToken ct)
    {
        var count=await db.StockChecks.FromSqlInterpolated($"SELECT * FROM dbo.StockChecks WITH(UPDLOCK,HOLDLOCK) WHERE StockCheckId={id}").AsNoTracking().SingleOrDefaultAsync(ct)
            ??throw Invalid("DOCUMENT","Không tìm thấy phiếu kiểm kê.");
        if(!Access.CanAccess(user,count.WarehouseId)||!await db.Employees.AnyAsync(x=>x.EmployeeId==employee&&x.IsActive,ct)
            ||(!user.IsInRole(Access.Admin)&&!await db.WarehouseEmployees.AnyAsync(x=>x.WarehouseId==count.WarehouseId&&x.EmployeeId==employee,ct)))
            throw new UnauthorizedAccessException("Kho ngoài phạm vi, phân công đã thay đổi hoặc nhân viên không hoạt động.");
        return count;
    }
    private async Task<LotCountDraftResult?> ReplayAsync(Guid request,int count,int employee,string hash,CancellationToken ct)
    {
        var saved=await db.Database.SqlQuery<Saved>($"SELECT StockCheckId,EmployeeId,Revision,RequestHash,Action,ObservationCount FROM dbo.LotCountCommands WHERE RequestId={request}").SingleOrDefaultAsync(ct);
        if(saved is null)return null;
        if(saved.StockCheckId!=count||saved.EmployeeId!=employee||saved.RequestHash!=hash)throw Invalid("REQUEST_REUSE","Mã yêu cầu đã dùng với hành động, dữ liệu hoặc nhân viên khác.");
        if(saved.Action=="C")
        {
            if(!await db.Database.SqlQuery<int>($"SELECT StockCheckId AS Value FROM dbo.LotCountSnapshots WHERE StockCheckId={count} AND CaptureRequestId={request}").AnyAsync(ct))
                throw Invalid("AUDIT","Receipt ảnh chụp không có ảnh chụp đã commit; cần đối soát.");
            var header=await SnapshotRowAsync(count,ct)??throw Invalid("AUDIT","Receipt thiếu ảnh chụp.");
            _=await ReadSnapshotAsync(header,ct);
        }
        else if(saved.ObservationCount<=0||await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.LotCountObservations WHERE RequestId={request}").SingleAsync(ct)!=saved.ObservationCount)
            throw Invalid("AUDIT","Receipt lượt đếm thiếu dữ liệu; cần đối soát trước khi replay.");
        return new(request,saved.Revision,true);
    }
    private Task<SnapshotRow?> SnapshotRowAsync(int id,CancellationToken ct)=>db.Database.SqlQuery<SnapshotRow>($"""
        SELECT StockCheckId,WarehouseId,CreatedByEmployeeId,CapturedAt,SourceVersion,CheckDate,RecountPolicyUpdatedAt,CellCount,ItemCount
        FROM dbo.LotCountSnapshots WHERE StockCheckId={id}
        """).SingleOrDefaultAsync(ct);
    private Task<bool> RecountsForAsync(int id,CancellationToken ct)=>(from r in db.Set<StockCheckRecount>()
        join d in db.StockCheckDetails on r.StockCheckDetailId equals d.StockCheckDetailId where d.StockCheckId==id select r).AnyAsync(ct);
    private static void Expected(Live live,string source,string policy,DateOnly day)
    {
        if(!string.Equals(live.SourceVersion,source,StringComparison.OrdinalIgnoreCase))throw Invalid("STALE_SOURCE","Nguồn kiểm kê hoặc tồn đã đổi; cần lập phiên mới.");
        if(!string.Equals(live.PolicyVersion,policy,StringComparison.OrdinalIgnoreCase))throw Invalid("STALE_POLICY","Chính sách kho đã đổi; tải lại trước khi lưu.");
        if(live.Day!=day)throw Invalid("STALE_DAY","Ngày địa phương của kho đã đổi; tải lại trước khi lưu.");
    }
    private static void EnsureSource(SnapshotRow stored,Live live,LotCountSnapshot snapshot)
    {
        if(stored.SourceVersion!=live.SourceVersion)throw Invalid("STALE_SOURCE","Tồn, nguồn hoặc chính sách kiểm kê đã thay đổi; cần lập phiên mới.");
        if(live.Now<snapshot.Session.CapturedAt)throw Invalid("CLOCK","Đồng hồ máy chủ lùi trước ảnh chụp kiểm kê.");
        LotCountPlanner.EnsureCurrent(snapshot,live.Snapshot.Cells,live.Snapshot.Balances);
    }
    private static DateTimeOffset Utc(DateTime at)=>new(DateTime.SpecifyKind(at,DateTimeKind.Utc));
    private static LotCountValidationException Invalid(string code,string message)=>new(code,message);
}
