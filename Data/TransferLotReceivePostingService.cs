using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record TransferLotReceivePostingResult(Guid RequestId,int TransferId,long PostingId,int TransferReceiptId,bool AlreadyPosted);

public static class TransferLotReceivePostingRules
{
    /// <summary>A new known arrival cannot supply a fictional age to older positive stock of the same lot.</summary>
    public static void ValidateDestinationAge(int warehouse,DateTimeOffset now,IReadOnlyList<TransferLotReceiveOriginSnapshot> origins,IReadOnlyList<TransferLotBalance> balances)
    {
        ArgumentNullException.ThrowIfNull(origins);ArgumentNullException.ThrowIfNull(balances);
        if(warehouse<=0)throw new TransferLotValidationException("WAREHOUSE","Kho đích không hợp lệ.");
        var incoming=origins.Where(x=>x.Quantity>0).Select(x=>(x.ProductId,x.LotId)).ToHashSet();
        if(balances.Any(x=>x.WarehouseId==warehouse&&x.Quantity>0&&incoming.Contains((x.Lot.ProductId,x.Lot.LotId))&&(x.ReceivedAt is null||x.ReceivedAt>now)))
            throw new TransferLotValidationException("LEGACY_AGE","Lô đích còn tồn dương nhưng thiếu/tuổi nhận tương lai. Đối soát nguồn tuổi cũ trước khi cộng nhận mới.");
    }
}

public sealed partial class TransferLotReceiveDraftService
{
    private sealed record PostedRow(long PostingId,int PostedBy,int? TransferReceiptId,int? TransferId,DateTime PostedAt,string? Note);
    private sealed record AuditHeader(int TransferReceiptId,int TransferId,long ShipmentPostingId,Guid DraftRequestId,int FromWarehouseId,int ToWarehouseId,DateOnly WarehouseDate,int? LossConfirmedByEmployeeId);
    private sealed record NativeReceiptRow(int TransferDetailId,decimal Quantity,decimal LostQuantity);
    private sealed record AuditLine(long ShipmentItemId,int TransferDetailId,int WarehouseId,int LocationId,int ProductId,int LotId,decimal Quantity,decimal LostQuantity,DateTime? ArrivalAtUtc,int? LossConfirmedByEmployeeId);

    public async Task<TransferLotReceivePostingResult> PostAsync(ClaimsPrincipal user,Guid requestId,int transferId,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(requestId==Guid.Empty||transferId<=0)throw Invalid("REQUEST","Cần đúng mã nháp nhận đã lưu và phiếu chuyển.");
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);await LockAsync(ct);
        var h=await SavedAsync(requestId,ct)??throw Invalid("NO_DRAFT","Chưa có nháp nhận bất biến cho mã yêu cầu này.");
        if(h.EmployeeId!=employee||h.TransferId!=transferId)throw Invalid("REQUEST_REUSE","Mã nhận đã thuộc phiếu hoặc nhân viên khác.");
        var authority=await AuthorityAsync(user,employee,h.FromWarehouseId,h.ToWarehouseId,h.LossAuthorizedByEmployeeId is not null,ct);
        var payload=await VerifyStoredAsync(h,ct);
        var posted=await PostedAsync(requestId,ct);
        if(posted is not null)
        {
            await VerifyPostedAsync(h,payload,posted,ct);await tr.CommitAsync(ct);
            return new(requestId,transferId,posted.PostingId,posted.TransferReceiptId!.Value,true);
        }
        var document=await DocumentAsync(transferId,ct);var live=await ReadLiveAsync(document,authority,ct);
        if(live.Revision!=h.Revision)throw Invalid("STALE_REVISION","Đã có nháp nhận mới hơn; xác nhận lại intent hiện tại.");
        if(!string.Equals(live.SourceVersion,h.SourceVersion,StringComparison.OrdinalIgnoreCase))throw Invalid("STALE_SOURCE","Tiến độ, tồn/metadata đích hoặc nguồn đã đổi sau khi lưu nhận.");
        if(!string.Equals(live.PolicyVersion,h.PolicyVersion,StringComparison.OrdinalIgnoreCase))throw Invalid("STALE_POLICY","Policy kho đích đã đổi sau khi lưu nhận.");
        if(live.WarehouseDate!=h.WarehouseDate)throw Invalid("STALE_DAY","Ngày địa phương kho đích đã đổi; lập nháp nhận mới.");
        var native=payload.Native.Where(x=>x.IsSelected).Select(x=>new TransferLotNativeReceiveInput(x.TransferDetailId,x.Quantity,x.LostQuantity)).ToArray();
        var lots=payload.Origins.Where(x=>x.Quantity+x.LostQuantity>0).Select(x=>new TransferLotReceiveInput(x.ShipmentItemId,x.Quantity,x.LostQuantity)).ToArray();
        var plan=TransferLotPlanner.PlanReceive(live.Document,live.Policy,live.SnapshotAtUtc,live.Lines,live.Locations,live.Shipment,live.Origins,live.Settlements,
            live.NativeProgress,native,lots,live.CurrentLots,live.DestinationBalances,authority,h.Note);
        TransferLotReceivePostingRules.ValidateDestinationAge(h.ToWarehouseId,live.SnapshotAtUtc,payload.Origins,live.DestinationBalances);
        string json=JsonSerializer.Serialize(native.Select(x=>new{LineId=x.TransferDetailId,x.Quantity,x.LostQuantity}));
        // The outer transaction retains current authorization/snapshot locks. Native BEGIN/COMMIT is nested;
        // native CATCH rolls the whole transaction back. No retry or second request is generated here.
        await new StockPostingService(db).ReceiveTransferAsync(transferId,employee,h.ToWarehouseId,requestId,json,h.Note,ct,lotAdapterTransaction:true);
        posted=await PostedAsync(requestId,ct)??throw Invalid("AUDIT","Không tìm thấy receipt vừa ghi; không tự gửi lại yêu cầu.");
        await VerifyPostedAsync(h,payload,posted,ct);
        var current=await db.Database.SqlQuery<TransferLotNativeProgress>($"SELECT TransferDetailId,Received,Lost,Pending FROM dbo.TransferLineProgress WHERE TransferId={transferId}").ToArrayAsync(ct);
        if(current.Length!=plan.NativeProgress.Count||plan.NativeProgress.Any(x=>!current.Contains(x)))throw Invalid("AUDIT","Tiến độ sau ghi khác đúng hai lượng nhận/mất đã xác nhận.");
        string status=await db.StockTransfers.Where(x=>x.TransferId==transferId).Select(x=>x.Status).SingleAsync(ct);
        if(status!=(plan.IsComplete?"COMPLETED":"IN_TRANSIT"))throw Invalid("AUDIT","Trạng thái native sau nhận không khớp pending đầy đủ.");
        await EnsureDayAsync(live,ct);await tr.CommitAsync(ct);
        return new(requestId,transferId,posted.PostingId,posted.TransferReceiptId!.Value,false);
    }
    private Task<PostedRow?> PostedAsync(Guid request,CancellationToken ct)=>db.Database.SqlQuery<PostedRow>($"""
        SELECT p.PostingId,p.PostedBy,p.TransferReceiptId,r.TransferId,p.PostedAt,r.Note FROM dbo.StockPostings p
         LEFT JOIN dbo.TransferReceipts r ON r.TransferReceiptId=p.TransferReceiptId WHERE p.RequestId={request}
        """).SingleOrDefaultAsync(ct);
    private async Task VerifyPostedAsync(TransferLotReceiveDraftSeal h,StoredPayload payload,PostedRow p,CancellationToken ct)
    {
        if(p.PostedBy!=h.EmployeeId||p.TransferId!=h.TransferId||p.TransferReceiptId is null||!string.Equals(p.Note,h.Note,StringComparison.Ordinal))
            throw Invalid("AUDIT","Mã yêu cầu native không thuộc đúng receipt/actor/ghi chú đã lưu.");
        var header=await db.Database.SqlQuery<AuditHeader>($"""
            SELECT TransferReceiptId,TransferId,ShipmentPostingId,DraftRequestId,FromWarehouseId,ToWarehouseId,WarehouseDate,LossConfirmedByEmployeeId
            FROM dbo.TransferLotReceivePostings WHERE PostingId={p.PostingId}
            """).SingleOrDefaultAsync(ct);
        if(header is null||header.TransferReceiptId!=p.TransferReceiptId||header.TransferId!=h.TransferId||header.ShipmentPostingId!=h.ShipmentPostingId||header.DraftRequestId!=h.RequestId
            ||header.FromWarehouseId!=h.FromWarehouseId||header.ToWarehouseId!=h.ToWarehouseId||header.WarehouseDate!=h.WarehouseDate||header.LossConfirmedByEmployeeId!=h.LossAuthorizedByEmployeeId)
            throw Invalid("AUDIT","Receipt native thiếu/lệch header audit lô; dừng để đối soát trước replay.");
        var native=await db.Database.SqlQuery<NativeReceiptRow>($"SELECT TransferDetailId,Quantity,LostQuantity FROM dbo.TransferReceiptDetails WHERE TransferReceiptId={p.TransferReceiptId}").ToArrayAsync(ct);
        var expectedNative=payload.Native.Where(x=>x.IsSelected).ToArray();
        if(native.Length!=expectedNative.Length||expectedNative.Any(x=>!native.Any(n=>n.TransferDetailId==x.TransferDetailId&&n.Quantity==x.Quantity&&n.LostQuantity==x.LostQuantity)))
            throw Invalid("AUDIT","Receipt native không khớp riêng lượng nhận và mất trên từng dòng.");
        var rows=await db.Database.SqlQuery<AuditLine>($"""
            SELECT ShipmentItemId,TransferDetailId,WarehouseId,LocationId,ProductId,LotId,Quantity,LostQuantity,ArrivalAtUtc,LossConfirmedByEmployeeId
            FROM dbo.TransferLotReceivePostingLines WHERE PostingId={p.PostingId}
            """).ToArrayAsync(ct);
        var expectedLots=payload.Origins.Where(x=>x.Quantity+x.LostQuantity>0).ToArray();
        if(rows.Length!=expectedLots.Length||expectedLots.Any(x=>!rows.Any(r=>r.ShipmentItemId==x.ShipmentItemId&&r.TransferDetailId==x.TransferDetailId&&r.ProductId==x.ProductId&&r.LotId==x.LotId
            &&r.WarehouseId==h.ToWarehouseId&&r.LocationId==payload.Native.Single(n=>n.TransferDetailId==x.TransferDetailId).ToLocationId&&r.Quantity==x.Quantity&&r.LostQuantity==x.LostQuantity
            &&r.ArrivalAtUtc==(x.Quantity>0?p.PostedAt:null)&&r.LossConfirmedByEmployeeId==(x.LostQuantity>0?h.EmployeeId:null))))
            throw Invalid("AUDIT","Receipt lô thiếu/lệch item nguồn, ô đích, hai lượng, tuổi nhận thật hoặc người xác nhận mất.");
    }
}
