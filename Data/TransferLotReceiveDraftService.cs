using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record TransferLotReceiveDraftPreview(string SourceVersion,string PolicyVersion,int Revision,DateOnly WarehouseDate,DateTimeOffset SnapshotAtUtc,
    WarehouseLotPolicy Policy,TransferLotDocument Document,TransferLotShipment Shipment,IReadOnlyList<TransferLotLine> Lines,IReadOnlyList<TransferLotLocation> Locations,
    IReadOnlyList<TransferLotOrigin> Origins,IReadOnlyList<TransferLotSettlement> Settlements,IReadOnlyList<TransferLotNativeProgress> NativeProgress,
    IReadOnlyList<LotReceiptIdentity> CurrentLots,IReadOnlyList<TransferLotBalance> DestinationBalances,IReadOnlyList<TransferLotDraftProductSnapshot> Products,
    TransferLotReceiveAuthority Authority);

/// <summary>Isolated receipt drafts; the posting partial delegates physical receipt to the native transaction.</summary>
public sealed partial class TransferLotReceiveDraftService(WarehouseDbContext db)
{
    public async Task<TransferLotReceiveDraftPreview> PreviewAsync(ClaimsPrincipal user,int transferId,CancellationToken ct)
    {
        int employee=ValidateAccess(user);if(transferId<=0)throw Invalid("REQUEST","Phiếu nhận chuyển không hợp lệ.");
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);await LockAsync(ct);
        var document=await DocumentAsync(transferId,ct);var authority=await AuthorityAsync(user,employee,document.FromWarehouseId,document.ToWarehouseId,false,ct);
        var preview=await ReadLiveAsync(document,authority,ct);await tr.CommitAsync(ct);return preview;
    }
    public async Task<TransferLotReceiveDraftResult> SaveAsync(ClaimsPrincipal user,Guid requestId,int transferId,int expectedRevision,string expectedSourceVersion,
        string expectedPolicyVersion,DateOnly expectedWarehouseDate,IReadOnlyList<TransferLotNativeReceiveInput> nativeInputs,
        IReadOnlyList<TransferLotReceiveInput> lotInputs,string? note,CancellationToken ct)
    {
        int employee=ValidateAccess(user);if(requestId==Guid.Empty)throw Invalid("REQUEST","Thiếu mã yêu cầu lưu nháp nhận lô.");
        ArgumentNullException.ThrowIfNull(nativeInputs);ArgumentNullException.ThrowIfNull(lotInputs);
        var nativeOwned=nativeInputs.ToArray();var lotsOwned=lotInputs.ToArray();
        string hash=TransferLotReceiveDraftRequest.Hash(transferId,expectedRevision,expectedSourceVersion,expectedPolicyVersion,expectedWarehouseDate,nativeOwned,lotsOwned,note);
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);await LockAsync(ct);
        var saved=await SavedAsync(requestId,ct);
        if(saved is not null)
        {
            if(saved.TransferId!=transferId||saved.EmployeeId!=employee||saved.RequestHash!=hash)throw Invalid("REQUEST_REUSE","Mã lưu nhận đã thuộc phiếu, nhân viên hoặc intent khác.");
            await AuthorityAsync(user,employee,saved.FromWarehouseId,saved.ToWarehouseId,saved.LossAuthorizedByEmployeeId is not null,ct);
            await VerifyStoredAsync(saved,ct);await tr.CommitAsync(ct);return new(requestId,transferId,saved.Revision,true);
        }
        var document=await DocumentAsync(transferId,ct);
        var authority=await AuthorityAsync(user,employee,document.FromWarehouseId,document.ToWarehouseId,nativeOwned.Any(x=>x.LostQuantity>0),ct);
        var live=await ReadLiveAsync(document,authority,ct);
        if(live.Revision!=expectedRevision)throw Invalid("STALE_REVISION","Nháp nhận đã đổi; đọc lại trước khi xác nhận.");
        if(!string.Equals(live.SourceVersion,expectedSourceVersion,StringComparison.OrdinalIgnoreCase))throw Invalid("STALE_SOURCE","Nguồn xuất, tiến độ nhận/mất, tồn đích hoặc metadata đã đổi.");
        if(!string.Equals(live.PolicyVersion,expectedPolicyVersion,StringComparison.OrdinalIgnoreCase))throw Invalid("STALE_POLICY","Chính sách kho đích đã đổi.");
        if(live.WarehouseDate!=expectedWarehouseDate)throw Invalid("STALE_DAY","Đã qua ngày địa phương kho đích; tải lại nháp nhận.");
        var plan=TransferLotPlanner.PlanReceive(live.Document,live.Policy,live.SnapshotAtUtc,live.Lines,live.Locations,live.Shipment,live.Origins,live.Settlements,
            live.NativeProgress,nativeOwned,lotsOwned,live.CurrentLots,live.DestinationBalances,authority,note);
        var selected=nativeOwned.ToDictionary(x=>x.TransferDetailId);var progress=live.NativeProgress.ToDictionary(x=>x.TransferDetailId);
        var native=live.Lines.Select(x=>{selected.TryGetValue(x.TransferDetailId,out var input);var p=progress[x.TransferDetailId];
            return new TransferLotReceiveNativeSnapshot(x.TransferDetailId,x.ProductId,x.FromLocationId,x.ToLocationId,x.Quantity,x.IsTracked,p.Received,p.Lost,p.Pending,input is not null,input?.Quantity??0,input?.LostQuantity??0);}).ToArray();
        var allocations=plan.Allocations.ToDictionary(x=>x.Origin.ShipmentItemId);
        var origins=live.Origins.Select(x=>{allocations.TryGetValue(x.ShipmentItemId,out var input);var previous=live.Settlements.Where(s=>s.ShipmentItemId==x.ShipmentItemId);
            return new TransferLotReceiveOriginSnapshot(x.ShipmentItemId,x.TransferDetailId,x.Lot.ProductId,x.Lot.LotId,x.Quantity,previous.Sum(s=>s.Quantity),previous.Sum(s=>s.LostQuantity),
                input?.Quantity??0,input?.LostQuantity??0,input?.ExpectedDestinationBalanceVersion);}).ToArray();
        var h=new TransferLotReceiveDraftSeal(requestId,transferId,live.Shipment.PostingId,document.FromWarehouseId,document.ToWarehouseId,checked(expectedRevision+1),expectedRevision,
            employee,live.SourceVersion,hash,live.PolicyVersion,live.WarehouseDate,live.SnapshotAtUtc.UtcDateTime,plan.Note,nativeOwned.Any(x=>x.LostQuantity>0)?employee:null,
            native.Length,live.Products.Count,origins.Length,nativeOwned.Length,lotsOwned.Length);
        string frozen=TransferLotReceiveDraftRequest.SealHash(h,native,live.Products,origins);
        TransferLotReceiveDraftRequest.Verify(h,native,live.Products,origins,frozen);
        string nativeJson=JsonSerializer.Serialize(native),productJson=JsonSerializer.Serialize(live.Products);
        string originJson=JsonSerializer.Serialize(origins.Select(x=>new{x.ShipmentItemId,x.TransferDetailId,x.ProductId,x.LotId,x.ShippedQuantity,x.PriorReceived,x.PriorLost,x.Quantity,x.LostQuantity,
            DestinationBalanceVersion=x.DestinationBalanceVersion is null?null:"0x"+x.DestinationBalanceVersion}));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.TransferLotReceiveDrafts(RequestId,TransferId,ShipmentPostingId,FromWarehouseId,ToWarehouseId,Revision,ExpectedRevision,EmployeeId,SourceVersion,RequestHash,FrozenHash,
             PolicyVersion,PlannedWarehouseDate,SnapshotAtUtc,Note,LossAuthorizedByEmployeeId,NativeCount,ProductCount,OriginCount,NativeInputCount,LotInputCount)
            VALUES({requestId},{transferId},{h.ShipmentPostingId},{h.FromWarehouseId},{h.ToWarehouseId},{h.Revision},{expectedRevision},{employee},{h.SourceVersion},{hash},{frozen},
             {Convert.FromHexString(h.PolicyVersion)},{h.WarehouseDate},{h.SnapshotAtUtc},{h.Note},{h.LossAuthorizedByEmployeeId},{h.NativeCount},{h.ProductCount},{h.OriginCount},{h.NativeInputCount},{h.LotInputCount});
            INSERT dbo.TransferLotReceiveDraftNativeLines(RequestId,TransferDetailId,ProductId,FromLocationId,ToLocationId,ShippedQuantity,IsTracked,PriorReceived,PriorLost,PriorPending,IsSelected,Quantity,LostQuantity)
            SELECT {requestId},TransferDetailId,ProductId,FromLocationId,ToLocationId,ShippedQuantity,IsTracked,PriorReceived,PriorLost,PriorPending,IsSelected,Quantity,LostQuantity
            FROM OPENJSON({nativeJson}) WITH(TransferDetailId int,ProductId int,FromLocationId int,ToLocationId int,ShippedQuantity decimal(18,2),IsTracked bit,
             PriorReceived decimal(18,2),PriorLost decimal(18,2),PriorPending decimal(18,2),IsSelected bit,Quantity decimal(18,2),LostQuantity decimal(18,2));
            INSERT dbo.TransferLotReceiveDraftProducts(RequestId,ProductId,ExpiryRequired) SELECT {requestId},ProductId,ExpiryRequired FROM OPENJSON({productJson}) WITH(ProductId int,ExpiryRequired bit);
            INSERT dbo.TransferLotReceiveDraftOrigins(RequestId,ShipmentItemId,TransferId,TransferDetailId,ProductId,LotId,ShippedQuantity,PriorReceived,PriorLost,Quantity,LostQuantity,DestinationBalanceVersion)
            SELECT {requestId},ShipmentItemId,{transferId},TransferDetailId,ProductId,LotId,ShippedQuantity,PriorReceived,PriorLost,Quantity,LostQuantity,CONVERT(binary(8),DestinationBalanceVersion,1)
            FROM OPENJSON({originJson}) WITH(ShipmentItemId bigint,TransferDetailId int,ProductId int,LotId int,ShippedQuantity decimal(18,2),PriorReceived decimal(18,2),PriorLost decimal(18,2),
             Quantity decimal(18,2),LostQuantity decimal(18,2),DestinationBalanceVersion varchar(18));
            """,ct);
        await VerifyStoredAsync(h,ct);await EnsureDayAsync(live,ct);await tr.CommitAsync(ct);return new(requestId,transferId,h.Revision,false);
    }
    private int ValidateAccess(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if(user.Identity?.IsAuthenticated!=true||!Access.Can(user,Access.WarehouseRead)||!(Access.Can(user,Access.Receive)||Access.Can(user,Access.PostTransfer))
            ||!int.TryParse(user.FindFirst(Access.EmployeeClaim)?.Value,NumberStyles.None,CultureInfo.InvariantCulture,out int employee)||employee<=0)
            throw new UnauthorizedAccessException("Cần quyền xem kho, nhận/xác nhận chuyển và nhân viên hợp lệ.");
        if(!db.Database.GetDbConnection().Database.StartsWith("QuanLyKho_Integration_Lots_",StringComparison.Ordinal))throw new InvalidOperationException("Nháp nhận lô hiện chỉ mở trên database diễn tập riêng.");
        if(db.Database.CurrentTransaction is not null)throw new InvalidOperationException("Nháp nhận lô cần transaction riêng.");return employee;
    }
    private async Task<TransferLotReceiveAuthority> AuthorityAsync(ClaimsPrincipal user,int employee,int from,int to,bool loss,CancellationToken ct)
    {
        bool admin=user.IsInRole(Access.Admin);
        async Task<bool> Scope(int warehouse)=>Access.CanAccess(user,warehouse)&&(admin||await db.WarehouseEmployees.AnyAsync(x=>x.WarehouseId==warehouse&&x.EmployeeId==employee,ct));
        if(!await db.Employees.AnyAsync(x=>x.EmployeeId==employee&&x.IsActive,ct)||!await Scope(to))throw new UnauthorizedAccessException("Nhân viên hoặc phân công kho đích không còn hợp lệ.");
        bool source=await Scope(from),manager=Access.Can(user,Access.PostTransfer);
        if(loss&&(!source||!manager))throw new UnauthorizedAccessException("Xác nhận mất cần quyền quản lý và phân công hiện tại ở cả hai kho.");
        return new(employee,source,true,true,manager);
    }
    private Task LockAsync(CancellationToken ct)=>db.Database.ExecuteSqlRawAsync("""
        DECLARE @lock int;EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 52602,'Cannot lock transfer receipt preparation.',1;
        """,ct);
    private async Task<StockTransfer> DocumentAsync(int id,CancellationToken ct)=>await db.StockTransfers.FromSqlInterpolated($"SELECT * FROM dbo.StockTransfers WITH(UPDLOCK,HOLDLOCK) WHERE TransferId={id}").AsNoTracking().SingleOrDefaultAsync(ct)
        ??throw Invalid("DOCUMENT","Không tìm thấy phiếu chuyển cần nhận.");
    private Task<TransferLotReceiveDraftSeal?> SavedAsync(Guid request,CancellationToken ct)=>db.Database.SqlQuery<TransferLotReceiveDraftSeal>($"""
        SELECT RequestId,TransferId,ShipmentPostingId,FromWarehouseId,ToWarehouseId,Revision,ExpectedRevision,EmployeeId,SourceVersion,RequestHash,
         CONVERT(varchar(16),CONVERT(binary(8),PolicyVersion),2) AS PolicyVersion,PlannedWarehouseDate AS WarehouseDate,SnapshotAtUtc,Note,LossAuthorizedByEmployeeId,NativeCount,ProductCount,OriginCount,NativeInputCount,LotInputCount
        FROM dbo.TransferLotReceiveDrafts WHERE RequestId={request}
        """).SingleOrDefaultAsync(ct);
    private sealed record StoredPayload(TransferLotReceiveNativeSnapshot[] Native,TransferLotDraftProductSnapshot[] Products,TransferLotReceiveOriginSnapshot[] Origins);
    private async Task<StoredPayload> VerifyStoredAsync(TransferLotReceiveDraftSeal h,CancellationToken ct)
    {
        var native=await db.Database.SqlQuery<TransferLotReceiveNativeSnapshot>($"SELECT TransferDetailId,ProductId,FromLocationId,ToLocationId,ShippedQuantity,IsTracked,PriorReceived,PriorLost,PriorPending,IsSelected,Quantity,LostQuantity FROM dbo.TransferLotReceiveDraftNativeLines WHERE RequestId={h.RequestId}").ToArrayAsync(ct);
        var products=await db.Database.SqlQuery<TransferLotDraftProductSnapshot>($"SELECT ProductId,ExpiryRequired FROM dbo.TransferLotReceiveDraftProducts WHERE RequestId={h.RequestId}").ToArrayAsync(ct);
        var origins=await db.Database.SqlQuery<TransferLotReceiveOriginSnapshot>($"""
            SELECT ShipmentItemId,TransferDetailId,ProductId,LotId,ShippedQuantity,PriorReceived,PriorLost,Quantity,LostQuantity,CONVERT(varchar(16),CONVERT(binary(8),DestinationBalanceVersion),2) AS DestinationBalanceVersion
            FROM dbo.TransferLotReceiveDraftOrigins WHERE RequestId={h.RequestId}
            """).ToArrayAsync(ct);
        string frozen=await db.Database.SqlQuery<string>($"SELECT FrozenHash AS Value FROM dbo.TransferLotReceiveDrafts WHERE RequestId={h.RequestId}").SingleAsync(ct);
        TransferLotReceiveDraftRequest.Verify(h,native,products,origins,frozen);
        return new(native,products,origins);
    }
    private async Task EnsureDayAsync(TransferLotReceiveDraftPreview p,CancellationToken ct)
    {
        DateOnly? actual=await db.Database.SqlQuery<DateOnly?>($"""
            SELECT CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE z.name) AS Value FROM dbo.WarehouseLotPolicies p JOIN sys.time_zone_info z ON z.name=p.WindowsTimeZoneId
            WHERE p.WarehouseId={p.Document.ToWarehouseId} AND p.PolicyApproved=1 AND p.Version={Convert.FromHexString(p.PolicyVersion)} AND NULLIF(LTRIM(RTRIM(p.PolicyEvidence)),N'') IS NOT NULL
            """).SingleOrDefaultAsync(ct);
        if(actual!=p.WarehouseDate)throw Invalid("STALE_DAY","Ngày/policy kho đích đã đổi trong lúc lưu; nháp nhận đã rollback.");
    }
    private static TransferLotValidationException Invalid(string code,string message)=>new(code,message);
}
