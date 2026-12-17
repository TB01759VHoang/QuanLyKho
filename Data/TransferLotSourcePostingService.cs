using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record TransferLotSourcePostingResult(Guid RequestId, int TransferId, TransferLotDraftMode Mode, long PostingId, bool AlreadyPosted);
public enum TransferLotSourceRequestState { Missing, Saved, Posted }
public sealed record TransferLotSourceRequestStatus(Guid RequestId, int TransferId, TransferLotDraftMode Mode,
    TransferLotSourceRequestState State, int? Revision, long? PostingId, string? IntentHash = null);
public sealed record TransferLotSourceNativePosting(long PostingId, Guid RequestId, int PostedBy, int? TransferId,
    bool IsTransferDispatch, int? TransferReceiptId, DateTime PostedAt);
public sealed record TransferLotSourceAuditHeader(long PostingId, int TransferId, Guid DraftRequestId, int FromWarehouseId,
    int ToWarehouseId, string Mode, DateOnly WarehouseDate, DateTime ValidatedAtUtc);
public sealed record TransferLotSourceAuditLine(long ShipmentItemId, int TransferId, Guid DraftRequestId,
    int FromWarehouseId, int ToWarehouseId, string Mode, int TransferDetailId, int FromLocationId, int ToLocationId,
    int ProductId, int LotId, decimal Quantity, string BalanceVersion, string LotCode,
    DateOnly? ManufactureDate, DateOnly? ExpiryDate, bool IsVerified, DateTime? SourceReceivedAt, bool IsOpeningCohort);

/// <summary>Source posting checks, shared by the real adapter and SQL-free business tests.</summary>
public static partial class TransferLotSourcePostingRules
{
    [GeneratedRegex("\\AQuanLyKho_Integration_Lots_[A-Za-z0-9_]{1,100}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex IsolatedCatalog();

    public static int ValidateActor(ClaimsPrincipal user, string catalog)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (user.Identity?.IsAuthenticated != true || !Access.Can(user, Access.WarehouseRead)
            || !(Access.Can(user, Access.PostTransfer) || Access.Can(user, Access.Export))
            || !int.TryParse(user.FindFirst(Access.EmployeeClaim)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int employee) || employee <= 0)
            throw new UnauthorizedAccessException("Cần quyền ghi sổ chuyển/xuất, xem kho và nhân viên hợp lệ.");
        if (!IsolatedCatalog().IsMatch(catalog)) throw new InvalidOperationException("Ghi sổ chuyển lô chỉ mở trên database tích hợp lô riêng.");
        return employee;
    }

    public static TransferLotDraftMode ReadMode(string code) => code switch
    {
        "M" => TransferLotDraftMode.Move,
        "S" => TransferLotDraftMode.Ship,
        _ => throw Invalid("AUDIT", "Nháp chuyển có loại ghi sổ không hợp lệ.")
    };

    public static void RequireModeAccess(ClaimsPrincipal user, TransferLotDraftMode mode)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (mode is not (TransferLotDraftMode.Move or TransferLotDraftMode.Ship)) throw Invalid("AUDIT", "Loại ghi sổ không hợp lệ.");
        if (user.Identity?.IsAuthenticated != true || !Access.Can(user, Access.WarehouseRead)
            || !(Access.Can(user, Access.PostTransfer) || mode == TransferLotDraftMode.Ship && Access.Can(user, Access.Export)))
            throw new UnauthorizedAccessException("Quyền xuất nguồn không thay thế quyền chốt chuyển nội bộ.");
    }

    public static void ValidateLive(TransferLotDraftSeal saved, TransferLotDraftPreview live, IReadOnlyList<TransferLotDraftInput> inputs)
    {
        var mode = ReadMode(saved.Mode);
        if (live.Mode != mode || live.Document.TransferId != saved.TransferId
            || live.Document.FromWarehouseId != saved.FromWarehouseId || live.Document.ToWarehouseId != saved.ToWarehouseId)
            throw Invalid("STALE_SOURCE", "Phiếu hoặc kho của nháp chuyển đã thay đổi.");
        if (live.Revision != saved.Revision) throw Invalid("STALE_REVISION", "Có nháp chuyển mới hơn; không ghi sổ phân bổ cũ.");
        if (!string.Equals(live.SourceVersion, saved.SourceVersion, StringComparison.OrdinalIgnoreCase))
            throw Invalid("STALE_SOURCE", "Phiếu, tồn, giữ hàng hoặc metadata đã đổi sau khi lưu phân bổ.");
        if (!string.Equals(live.PolicyVersion, saved.PolicyVersion, StringComparison.OrdinalIgnoreCase))
            throw Invalid("STALE_POLICY", "Policy kho nguồn đã thay đổi.");
        if (live.WarehouseDate != saved.WarehouseDate) throw Invalid("STALE_DAY", "Đã qua ngày địa phương kho nguồn; lập lại phân bổ.");
        if (mode == TransferLotDraftMode.Move)
        {
            _ = TransferLotPlanner.PlanMove(live.Document, live.Policy, live.SnapshotAtUtc, live.Lines, live.Locations, live.Balances,
                inputs.Select(x => new TransferLotMoveInput(x.TransferDetailId, x.LotId, x.Quantity, x.ExpectedBalanceVersion)).ToArray(),
                live.ExpiryRequired, live.ProtectedHeld);
            return;
        }
        var plan = live.DispatchPlan ?? throw Invalid("AUDIT", "Thiếu kế hoạch FEFO/FIFO hiện tại từ server.");
        if (plan.RequiresSourceReallocation) throw Invalid("REALLOCATION", "Cần sửa ô nguồn native tường minh theo đề nghị FEFO/FIFO.");
        var expected = plan.Allocations.Select(x => new TransferLotDraftInput(x.TransferDetailId, x.Lot.LotId, x.Quantity, x.BalanceVersion)).ToArray();
        string hash = TransferLotDraftRequest.Hash(mode, saved.TransferId, saved.ExpectedRevision,
            live.SourceVersion, live.PolicyVersion, live.WarehouseDate, expected);
        if (!string.Equals(hash, saved.RequestHash, StringComparison.Ordinal))
            throw Invalid("STALE_ALLOCATION", "Phân bổ đã lưu khác FEFO/FIFO hiện tại; không tự thay lô khi ghi sổ.");
    }

    public static void VerifyPosted(Guid requestId, TransferLotDraftSeal saved, TransferLotSourceNativePosting native,
        TransferLotSourceAuditHeader? header, IReadOnlyList<TransferLotDraftAllocationSnapshot> expected,
        IReadOnlyList<TransferLotSourceAuditLine> rows)
    {
        var mode = ReadMode(saved.Mode);
        if (requestId == Guid.Empty || native.PostingId <= 0 || native.RequestId != requestId || native.PostedBy != saved.EmployeeId
            || native.TransferId != saved.TransferId || native.TransferReceiptId is not null || native.IsTransferDispatch != (mode == TransferLotDraftMode.Ship)
            || native.PostedAt.AddMilliseconds(1) < saved.SnapshotAtUtc
            || header is null || header.PostingId != native.PostingId || header.TransferId != saved.TransferId || header.DraftRequestId != requestId
            || header.FromWarehouseId != saved.FromWarehouseId || header.ToWarehouseId != saved.ToWarehouseId || header.Mode != saved.Mode
            || header.WarehouseDate != saved.WarehouseDate || header.ValidatedAtUtc < saved.SnapshotAtUtc)
            throw Invalid("AUDIT", "Sổ native/header lô không thuộc đúng mã nháp, actor, chứng từ hoặc nguồn đã lưu.");
        if (expected.Count == 0 || expected.Count != saved.AllocationCount || rows.Count != expected.Count
            || rows.Any(x => x is null || x.ShipmentItemId <= 0 || x.TransferId != saved.TransferId || x.DraftRequestId != requestId
                || x.FromWarehouseId != saved.FromWarehouseId || x.ToWarehouseId != saved.ToWarehouseId || x.Mode != saved.Mode
                || string.IsNullOrEmpty(x.BalanceVersion))
            || rows.Select(x => x.ShipmentItemId).Distinct().Count() != rows.Count)
            throw Invalid("AUDIT", "Sổ lô nguồn thiếu hoặc sai item/nguồn bất biến.");
        var actual = rows.Select(x => new TransferLotDraftAllocationSnapshot(x.TransferDetailId, x.ProductId, x.LotId,
            x.FromLocationId, x.ToLocationId, x.Quantity, x.BalanceVersion.ToUpperInvariant(), x.LotCode,
            x.ManufactureDate, x.ExpiryDate, x.IsVerified, x.SourceReceivedAt, x.IsOpeningCohort))
            .OrderBy(x => x.TransferDetailId).ThenBy(x => x.LotId);
        var frozen = expected.Select(x => x with { BalanceVersion = x.BalanceVersion.ToUpperInvariant() })
            .OrderBy(x => x.TransferDetailId).ThenBy(x => x.LotId);
        if (!actual.SequenceEqual(frozen)) throw Invalid("AUDIT", "Sổ nguồn không khớp lượng, LotId, ô, metadata, tuổi hoặc rowversion đã đóng băng.");
    }

    private static TransferLotValidationException Invalid(string code, string text) => new(code, text);
}

/// <summary>Inactive source-side adapter. Every mutation still goes through native PostStockDocument and helper 025.</summary>
public sealed partial class TransferLotDraftService
{
    public async Task<TransferLotSourcePostingResult> PostAsync(ClaimsPrincipal user, Guid requestId, int transferId, CancellationToken ct)
    {
        int employee = ValidateSourcePostingRequest(user, requestId, transferId);
        await using var tr = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await LockAsync(ct);
        var saved = await OwnedSourceDraftAsync(user, employee, requestId, transferId, ct)
            ?? throw Invalid("NO_DRAFT", "Cần mã nháp chuyển bất biến đã lưu trước khi ghi sổ.");
        var mode = TransferLotSourcePostingRules.ReadMode(saved.Mode);
        var allocations = await SourcePostingAllocationsAsync(requestId, ct);
        var posted = await SourcePostedAsync(requestId, ct);
        if (posted is not null)
        {
            await VerifySourcePostedAsync(requestId, saved, allocations, posted, ct);
            await tr.CommitAsync(ct);
            return new(requestId, transferId, mode, posted.PostingId, true);
        }
        var document = await DocumentAsync(transferId, ct);
        var live = await ReadLiveAsync(document, ct);
        var input = allocations.Select(x => new TransferLotDraftInput(x.TransferDetailId, x.LotId, x.Quantity, x.BalanceVersion)).ToArray();
        TransferLotSourcePostingRules.ValidateLive(Seal(saved), live, input);
        // Keep authorization, source and draft locks across the nested native transaction.
        // Native CATCH rolls back the entire transaction. No automatic retry or new GUID.
        var posting = new StockPostingService(db);
        if (mode == TransferLotDraftMode.Ship) await posting.ShipTransferAsync(transferId, employee, saved.FromWarehouseId, requestId, ct, lotAdapterTransaction: true);
        else await posting.PostAsync("TRANSFER", transferId, employee, requestId, ct, lotAdapterTransaction: true);
        posted = await SourcePostedAsync(requestId, ct) ?? throw Invalid("AUDIT", "Chưa đối chiếu được bút toán nguồn vừa ghi; dừng gửi lại.");
        await VerifySourcePostedAsync(requestId, saved, allocations, posted, ct);
        string status = await db.StockTransfers.Where(x => x.TransferId == transferId).Select(x => x.Status).SingleAsync(ct);
        if (status != (mode == TransferLotDraftMode.Ship ? "IN_TRANSIT" : "COMPLETED"))
            throw Invalid("AUDIT", "Trạng thái native sau ghi nguồn không khớp loại chuyển.");
        await EnsureDayAsync(live, ct);
        await tr.CommitAsync(ct);
        return new(requestId, transferId, mode, posted.PostingId, false);
    }

    /// <summary>Point-in-time read only. Missing never authorizes abandoning an in-flight GUID.</summary>
    public async Task<TransferLotSourceRequestStatus> GetStatusAsync(ClaimsPrincipal user, Guid requestId, int transferId, CancellationToken ct)
    {
        int employee = ValidateSourcePostingRequest(user, requestId, transferId);
        await using var tr = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await LockAsync(ct);
        var saved = await OwnedSourceDraftAsync(user, employee, requestId, transferId, ct);
        var posted = await SourcePostedAsync(requestId, ct);
        if (saved is null)
        {
            var document = await DocumentAsync(transferId, ct);
            var currentMode = Mode(document.FromWarehouseId, document.ToWarehouseId);
            TransferLotSourcePostingRules.RequireModeAccess(user, currentMode);
            await AuthorizeAsync(user, employee, document.FromWarehouseId, document.ToWarehouseId, currentMode, ct);
            if (posted is not null) throw Invalid("AUDIT", "Mã ghi sổ tồn tại nhưng thiếu nháp nguồn tương ứng; cần đối soát.");
            await tr.CommitAsync(ct);
            return new(requestId, transferId, currentMode, TransferLotSourceRequestState.Missing, null, null);
        }
        var mode = TransferLotSourcePostingRules.ReadMode(saved.Mode);
        if (posted is not null) await VerifySourcePostedAsync(requestId, saved, await SourcePostingAllocationsAsync(requestId, ct), posted, ct);
        await tr.CommitAsync(ct);
        return new(requestId, transferId, mode, posted is null ? TransferLotSourceRequestState.Saved : TransferLotSourceRequestState.Posted,
            saved.Revision, posted?.PostingId, saved.RequestHash);
    }

    private int ValidateSourcePostingRequest(ClaimsPrincipal user, Guid requestId, int transferId)
    {
        int employee = TransferLotSourcePostingRules.ValidateActor(user, db.Database.GetDbConnection().Database);
        if (requestId == Guid.Empty || transferId <= 0) throw Invalid("REQUEST", "Cần đúng mã nháp chuyển và chứng từ hợp lệ.");
        if (db.Database.CurrentTransaction is not null) throw new InvalidOperationException("Adapter nguồn cần transaction riêng.");
        return employee;
    }

    private async Task<Saved?> OwnedSourceDraftAsync(ClaimsPrincipal user, int employee, Guid requestId, int transferId, CancellationToken ct)
    {
        var saved = await SavedAsync(requestId, ct);
        if (saved is null) return null;
        if (saved.EmployeeId != employee || saved.TransferId != transferId)
            throw Invalid("REQUEST_REUSE", "Mã nháp nguồn đã thuộc nhân viên hoặc phiếu khác.");
        var mode = TransferLotSourcePostingRules.ReadMode(saved.Mode);
        TransferLotSourcePostingRules.RequireModeAccess(user, mode);
        await AuthorizeAsync(user, employee, saved.FromWarehouseId, saved.ToWarehouseId, mode, ct);
        await VerifyReceiptAsync(requestId, saved, ct);
        return saved;
    }

    private Task<TransferLotDraftAllocationSnapshot[]> SourcePostingAllocationsAsync(Guid requestId, CancellationToken ct) =>
        db.Database.SqlQuery<TransferLotDraftAllocationSnapshot>($"""
            SELECT TransferDetailId,ProductId,LotId,FromLocationId,ToLocationId,Quantity,CONVERT(varchar(16),CONVERT(binary(8),ExpectedBalanceVersion),2) AS BalanceVersion,
                LotCode,ManufactureDate,ExpiryDate,IsVerified,SourceReceivedAt,IsOpeningCohort FROM dbo.TransferLotDraftAllocations WHERE RequestId={requestId}
            """).ToArrayAsync(ct);

    private Task<TransferLotSourceNativePosting?> SourcePostedAsync(Guid requestId, CancellationToken ct) =>
        db.Database.SqlQuery<TransferLotSourceNativePosting>($"""
            SELECT PostingId,RequestId,PostedBy,TransferId,IsTransferDispatch,TransferReceiptId,PostedAt FROM dbo.StockPostings WHERE RequestId={requestId}
            """).SingleOrDefaultAsync(ct);

    private async Task VerifySourcePostedAsync(Guid requestId, Saved saved, TransferLotDraftAllocationSnapshot[] allocations,
        TransferLotSourceNativePosting native, CancellationToken ct)
    {
        var header = await db.Database.SqlQuery<TransferLotSourceAuditHeader>($"""
            SELECT PostingId,TransferId,DraftRequestId,FromWarehouseId,ToWarehouseId,Mode,WarehouseDate,ValidatedAtUtc
                FROM dbo.TransferLotPostings WHERE PostingId={native.PostingId}
            """).SingleOrDefaultAsync(ct);
        var rows = await db.Database.SqlQuery<TransferLotSourceAuditLine>($"""
            SELECT ShipmentItemId,TransferId,DraftRequestId,FromWarehouseId,ToWarehouseId,Mode,TransferDetailId,FromLocationId,ToLocationId,
                ProductId,LotId,Quantity,CONVERT(varchar(16),CONVERT(binary(8),SourceBalanceVersion),2) AS BalanceVersion,LotCode,ManufactureDate,ExpiryDate,
                IsVerified,SourceReceivedAt,IsOpeningCohort FROM dbo.TransferLotPostingLines WHERE PostingId={native.PostingId}
            """).ToArrayAsync(ct);
        TransferLotSourcePostingRules.VerifyPosted(requestId, Seal(saved), native, header, allocations, rows);
    }
}
