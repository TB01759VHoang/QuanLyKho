using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace QuanLyKho.Data;

public enum TransferLotReceiveRequestState { Missing, Saved, Posted }
public sealed record TransferLotReceiveRequestStatus(Guid RequestId, int TransferId, TransferLotReceiveRequestState State,
    int? Revision, long? PostingId, int? TransferReceiptId);

public sealed partial class TransferLotReceiveDraftService
{
    /// <summary>Read-only reconciliation under the posting lock. Does not retry or infer success from current native status.</summary>
    public async Task<TransferLotReceiveRequestStatus> GetStatusAsync(ClaimsPrincipal user, Guid requestId, int transferId, CancellationToken ct)
    {
        int employee = ValidateAccess(user);
        if (requestId == Guid.Empty || transferId <= 0) throw Invalid("REQUEST", "Cần đúng mã yêu cầu và phiếu chuyển để kiểm tra kết quả nhận lô.");
        await using var tr = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await LockAsync(ct);
        var h = await SavedAsync(requestId, ct);
        if (h is null)
        {
            var document = await DocumentAsync(transferId, ct);
            await AuthorityAsync(user, employee, document.FromWarehouseId, document.ToWarehouseId, false, ct);
            if (await PostedAsync(requestId, ct) is not null) throw Invalid("AUDIT", "Có bút toán dùng mã yêu cầu nhưng thiếu nháp nhận để xác minh; dừng đối soát.");
            await tr.CommitAsync(ct);
            return new(requestId, transferId, TransferLotReceiveRequestState.Missing, null, null, null);
        }
        if (h.EmployeeId != employee || h.TransferId != transferId) throw Invalid("REQUEST_REUSE", "Mã nhận đã thuộc phiếu hoặc nhân viên khác.");
        await AuthorityAsync(user, employee, h.FromWarehouseId, h.ToWarehouseId, h.LossAuthorizedByEmployeeId is not null, ct);
        var payload = await VerifyStoredAsync(h, ct);
        var posted = await PostedAsync(requestId, ct);
        if (posted is null)
        {
            await tr.CommitAsync(ct);
            return new(requestId, transferId, TransferLotReceiveRequestState.Saved, h.Revision, null, null);
        }
        await VerifyPostedAsync(h, payload, posted, ct);
        await tr.CommitAsync(ct);
        return new(requestId, transferId, TransferLotReceiveRequestState.Posted, h.Revision, posted.PostingId, posted.TransferReceiptId!.Value);
    }
}
