using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[ApiController, Authorize(Policy = Access.WarehouseRead)]
[Route("Transfers/{id:int}/Lots/Source")]
[ServiceFilter(typeof(TransferLotSourceHttpGate))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TransferLotSourceController(ITransferLotSourceWorkflow workflow, IAntiforgery antiforgery,
    ILogger<TransferLotSourceController> logger) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> Preview(int id, CancellationToken ct) => ExecuteAsync(async () =>
    {
        ValidateId(id);
        var p = await workflow.PreviewAsync(User, id, ct);
        if (p.Document.TransferId != id || p.Document.FromWarehouseId <= 0 || p.Document.ToWarehouseId <= 0
            || p.Mode != (p.Document.FromWarehouseId == p.Document.ToWarehouseId ? TransferLotDraftMode.Move : TransferLotDraftMode.Ship)
            || p.Revision < 0 || p.Document.Status != "APPROVED" || p.Lines.Count is < 1 or > 50)
            throw new InvalidOperationException("Inconsistent source preview outcome.");
        return new TransferLotSourceHttpPreview(id, p.Document.FromWarehouseId, p.Document.ToWarehouseId, p.Document.Status, Mode(p.Mode),
            p.Revision, p.SourceVersion, p.PolicyVersion, p.WarehouseDate, p.SnapshotAtUtc, p.Policy.WindowsTimeZoneId,
            p.Policy.ExpiryDayInclusive, p.Policy.OpeningCohortFifoAllowed,
            Access.Can(User, Access.PostTransfer) || p.Mode == TransferLotDraftMode.Ship && Access.Can(User, Access.Export),
            p.Lines.Select(x => new TransferLotSourceHttpLine(x.TransferDetailId, x.ProductId, x.FromLocationId, x.ToLocationId, x.IsTracked, x.Quantity)).ToArray(),
            p.Locations.Select(x => new TransferLotSourceHttpLocation(x.LocationId, x.WarehouseId, x.IsQuarantine, x.IsActive)).ToArray(),
            p.Balances.Select(x => new TransferLotSourceHttpBalance(x.Lot.ProductId, x.Lot.LotId, x.LocationId, x.Lot.LotCode,
                x.Lot.ManufactureDate, x.Lot.ExpiryDate, x.Lot.IsVerified, x.IsActive, x.Quantity, x.BalanceVersion, x.ReceivedAt, x.IsOpeningCohort)).ToArray(),
            p.ExpiryRequired.OrderBy(x => x.Key).Select(x => new TransferLotSourceHttpProduct(x.Key, x.Value, p.ProtectedHeld.GetValueOrDefault(x.Key))).ToArray(),
            p.DispatchPlan?.RequiresSourceReallocation ?? false,
            p.DispatchPlan?.Allocations.Select(x => new TransferLotSourceHttpAllocation(x.TransferDetailId, x.Lot.LotId, x.Quantity, x.BalanceVersion)).ToArray() ?? [],
            p.DispatchPlan?.SuggestedPicks.Select(x => new TransferLotSourceHttpPick(x.ProductId, x.LotId, x.WarehouseId, x.LocationId, x.Quantity)).ToArray() ?? [],
            antiforgery.GetAndStoreTokens(HttpContext).RequestToken ?? throw new InvalidOperationException("Cannot issue antiforgery token."));
    });

    [HttpPost("Draft"), Consumes("application/json"), RequestSizeLimit(131072)]
    public Task<IActionResult> Save(int id, [FromBody] TransferLotSourceSaveRequest request, CancellationToken ct) => ExecuteAsync(async () =>
    {
        ValidateId(id);
        if (request.RequestId == Guid.Empty || request.Lots is null) throw InvalidRequest();
        var mode = request.DomainMode();
        string intentHash = TransferLotDraftRequest.Hash(mode, id, request.ExpectedRevision, request.SourceVersion, request.PolicyVersion, request.WarehouseDate, request.DomainLots());
        var result = await workflow.SaveAsync(User, id, request, ct);
        if (result.RequestId != request.RequestId || result.TransferId != id || result.Mode != mode || result.Revision != request.ExpectedRevision + 1)
            throw new InvalidOperationException("Inconsistent saved source outcome.");
        return new TransferLotSourceHttpSaved(result.RequestId, id, Mode(result.Mode), result.Revision, result.AlreadySaved, intentHash);
    });

    [HttpPost("Post"), Consumes("application/json"), RequestSizeLimit(1024)]
    public Task<IActionResult> Post(int id, [FromBody] TransferLotSourcePostRequest request, CancellationToken ct) => ExecuteAsync(async () =>
    {
        ValidateId(id); RequirePostingPermission();
        if (request.RequestId == Guid.Empty) throw InvalidRequest();
        var result = await workflow.PostAsync(User, id, request.RequestId, ct);
        if (result.RequestId != request.RequestId || result.TransferId != id || result.PostingId <= 0)
            throw new InvalidOperationException("Inconsistent posted source outcome.");
        return new TransferLotSourceHttpPosted(result.RequestId, id, Mode(result.Mode), result.PostingId, result.AlreadyPosted);
    });

    [HttpGet("Requests/{requestId:guid}")]
    public Task<IActionResult> Status(int id, Guid requestId, CancellationToken ct) => ExecuteAsync(async () =>
    {
        ValidateId(id); RequirePostingPermission();
        if (requestId == Guid.Empty) throw InvalidRequest();
        var result = await workflow.GetStatusAsync(User, id, requestId, ct);
        bool shape = result.State switch
        {
            TransferLotSourceRequestState.Missing => result.Revision is null && result.PostingId is null && result.IntentHash is null,
            TransferLotSourceRequestState.Saved => result.Revision > 0 && result.PostingId is null && ValidIntentHash(result.IntentHash),
            TransferLotSourceRequestState.Posted => result.Revision > 0 && result.PostingId > 0 && ValidIntentHash(result.IntentHash),
            _ => false
        };
        if (!shape || result.RequestId != requestId || result.TransferId != id) throw new InvalidOperationException("Inconsistent source status outcome.");
        return new TransferLotSourceHttpStatus(requestId, id, Mode(result.Mode), result.State.ToString().ToLowerInvariant(), result.Revision,
            result.PostingId?.ToString(CultureInfo.InvariantCulture), result.IntentHash);
    });

    private void RequirePostingPermission()
    { if (!(Access.Can(User, Access.PostTransfer) || Access.Can(User, Access.Export))) throw new UnauthorizedAccessException(); }
    private static bool ValidIntentHash(string? value) => value is not null && value.Length == 64 && value.All(Uri.IsHexDigit);
    private static string Mode(TransferLotDraftMode mode) => mode switch
    {
        TransferLotDraftMode.Move => "M", TransferLotDraftMode.Ship => "S", _ => throw new InvalidOperationException("Invalid source mode.")
    };
    private static void ValidateId(int id) { if (id <= 0) throw InvalidRequest(); }
    private static TransferLotValidationException InvalidRequest() => new("REQUEST", "Yêu cầu chuyển nguồn lô không hợp lệ.");
    private static bool BusinessConflict(string code) => code is "REQUEST" or "REQUEST_REUSE" or "DOCUMENT" or "MODE" or "SCOPE"
        or "NO_DRAFT" or "STALE_REVISION" or "STALE_SOURCE" or "STALE_POLICY" or "STALE_DAY" or "STALE_ALLOCATION" or "REALLOCATION"
        or "WAREHOUSE" or "SOURCE" or "LOCATION" or "POLICY" or "OPENING" or "RECONCILIATION" or "LEGACY_AGE"
        or "BALANCE_SNAPSHOT" or "INSUFFICIENT_ELIGIBLE" or "LOT_METADATA" or "BALANCE" or "STALE_BALANCE"
        or "DESTINATION_CAPACITY" or "HOLDS" or "INSUFFICIENT_BALANCE" or "LOT_INPUT" or "QUANTITY" or "TOTAL";
    private async Task<IActionResult> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try { return Ok(await action()); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TransferLotValidationException error) when (BusinessConflict(error.Code))
        { return Problem(statusCode: error.Code == "REQUEST" ? 400 : 409, title: "Chưa thể xác nhận chuyển nguồn lô", detail: error.Message, extensions: new Dictionary<string, object?> { ["code"] = error.Code }); }
        catch (SqlException error) when (StockPostingService.IsUserConflict(error.Number))
        { return Problem(statusCode: 409, title: "Chưa thể ghi sổ chuyển nguồn lô", detail: StockPostingService.MessageFor(error), extensions: new Dictionary<string, object?> { ["code"] = "POSTING_CONFLICT" }); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(error, "Lot transfer source failed for document {TransferId}; reconcile the original request before retrying", RouteData.Values["id"]);
            return Problem(statusCode: 500, title: "Chưa xác nhận được kết quả chuyển nguồn lô", detail: "Dừng gửi lại; tra cứu đúng mã nháp và liên hệ quản lý để đối soát.",
                extensions: new Dictionary<string, object?> { ["code"] = "SOURCE_UNCONFIRMED" });
        }
    }
}
