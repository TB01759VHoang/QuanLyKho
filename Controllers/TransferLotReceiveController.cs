using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[ApiController, Authorize(Policy = Access.WarehouseRead)]
[Route("Transfers/{id:int}/Lots/Receive")]
[ServiceFilter(typeof(TransferLotReceiveHttpGate))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TransferLotReceiveController(ITransferLotReceiveWorkflow workflow, IAntiforgery antiforgery, ILogger<TransferLotReceiveController> logger) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> Preview(int id, CancellationToken ct) => ExecuteAsync(async () =>
    {
        ValidateId(id);
        var p = await workflow.PreviewAsync(User, id, ct);
        var progress = p.NativeProgress.ToDictionary(x => x.TransferDetailId);
        var settled = p.Settlements.GroupBy(x => x.ShipmentItemId).ToDictionary(x => x.Key, x => (Received: x.Sum(y => y.Quantity), Lost: x.Sum(y => y.LostQuantity)));
        var lines = p.Lines.Select(x => new TransferLotReceiveHttpLine(x.TransferDetailId, x.ProductId, x.ToLocationId, x.IsTracked,
            x.Quantity, progress[x.TransferDetailId].Received, progress[x.TransferDetailId].Lost, progress[x.TransferDetailId].Pending)).ToArray();
        var origins = p.Origins.Select(x =>
        {
            var prior = settled.GetValueOrDefault(x.ShipmentItemId);
            return new TransferLotReceiveHttpOrigin(x.ShipmentItemId, x.TransferDetailId, x.Lot.LotId, x.Lot.LotCode,
                x.Lot.ManufactureDate, x.Lot.ExpiryDate, x.Quantity, prior.Received, prior.Lost, x.Quantity - prior.Received - prior.Lost);
        }).ToArray();
        return new TransferLotReceiveHttpPreview(id, p.Document.ToWarehouseId, p.Document.Status, p.Revision, p.SourceVersion, p.PolicyVersion, p.WarehouseDate,
            p.Authority.CanConfirmLoss && p.Authority.HasSourceWarehouse && p.Authority.HasDestinationWarehouse, lines, origins,
            antiforgery.GetAndStoreTokens(HttpContext).RequestToken ?? throw new InvalidOperationException("Cannot issue antiforgery token."));
    });

    [HttpPost("Draft"), Consumes("application/json"), RequestSizeLimit(131072)]
    public Task<IActionResult> Save(int id, [FromBody] TransferLotReceiveSaveRequest request, CancellationToken ct) => ExecuteAsync(async () =>
    {
        ValidateId(id);
        if (request.RequestId == Guid.Empty || request.NativeLines is null || request.Lots is null) throw InvalidRequest();
        _ = TransferLotReceiveDraftRequest.Hash(id, request.ExpectedRevision, request.SourceVersion, request.PolicyVersion, request.WarehouseDate, request.DomainNative(), request.DomainLots(), request.Note);
        if ((request.NativeLines.Any(x => x.LostQuantity > 0) || request.Lots.Any(x => x.LostQuantity > 0)) && !Access.Can(User, Access.PostTransfer)) throw new UnauthorizedAccessException();
        return await workflow.SaveAsync(User, id, request, ct);
    });

    [HttpPost("Post"), Consumes("application/json"), RequestSizeLimit(1024)]
    public Task<IActionResult> Post(int id, [FromBody] TransferLotReceivePostRequest request, CancellationToken ct) => ExecuteAsync(async () =>
    {
        ValidateId(id);
        if (request.RequestId == Guid.Empty) throw InvalidRequest();
        var posted = await workflow.PostAsync(User, id, request.RequestId, ct);
        return new TransferLotReceiveHttpPostingResult(posted.RequestId, posted.TransferId, posted.PostingId, posted.TransferReceiptId, posted.AlreadyPosted);
    });

    [HttpGet("Requests/{requestId:guid}")]
    public Task<IActionResult> Status(int id, Guid requestId, CancellationToken ct) => ExecuteAsync(async () =>
    {
        ValidateId(id);
        if (requestId == Guid.Empty) throw InvalidRequest();
        var result = await workflow.GetStatusAsync(User, id, requestId, ct);
        bool shape = result.State switch
        {
            TransferLotReceiveRequestState.Missing => result.Revision is null && result.PostingId is null && result.TransferReceiptId is null,
            TransferLotReceiveRequestState.Saved => result.Revision > 0 && result.PostingId is null && result.TransferReceiptId is null,
            TransferLotReceiveRequestState.Posted => result.Revision > 0 && result.PostingId > 0 && result.TransferReceiptId > 0,
            _ => false
        };
        if (!shape || result.RequestId != requestId || result.TransferId != id) throw new InvalidOperationException("Inconsistent receipt status outcome.");
        return new TransferLotReceiveHttpRequestStatus(requestId, id, result.State.ToString().ToLowerInvariant(), result.Revision,
            result.PostingId?.ToString(CultureInfo.InvariantCulture), result.TransferReceiptId);
    });

    private async Task<IActionResult> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try { return Ok(await action()); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (TransferLotValidationException error) when (BusinessConflict(error.Code))
        { return Problem(statusCode: error.Code == "REQUEST" ? 400 : 409, title: "Chưa thể xác nhận nhận lô", detail: error.Message, extensions: new Dictionary<string, object?> { ["code"] = error.Code }); }
        catch (SqlException error) when (StockPostingService.IsUserConflict(error.Number))
        { return Problem(statusCode: 409, title: "Chưa thể ghi sổ nhận lô", detail: StockPostingService.MessageFor(error), extensions: new Dictionary<string, object?> { ["code"] = "POSTING_CONFLICT" }); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(error, "Lot transfer receipt failed for document {TransferId}; verify the saved request before retrying", RouteData.Values["id"]);
            return Problem(statusCode: 500, title: "Chưa xác nhận được kết quả nhận lô", detail: "Dừng gửi lại; kiểm tra lịch sử mã yêu cầu và liên hệ quản lý để đối soát.", extensions: new Dictionary<string, object?> { ["code"] = "RECEIPT_UNCONFIRMED" });
        }
    }
    private static bool BusinessConflict(string code) => code is "REQUEST" or "REQUEST_REUSE" or "DOCUMENT" or "NO_DRAFT" or "STALE_SOURCE" or "STALE_POLICY" or "STALE_DAY" or "STALE_REVISION"
        or "LEGACY_AGE" or "LEGACY_PROVENANCE" or "LOT_METADATA" or "OPENING" or "POLICY" or "RECONCILIATION" or "SETTLEMENT_AUDIT" or "SHIPMENT" or "SOURCE" or "LOCATION" or "BALANCE_SNAPSHOT" or "INSUFFICIENT_ELIGIBLE";
    private static TransferLotValidationException InvalidRequest() => new("REQUEST", "Yêu cầu nhận lô không hợp lệ; kiểm tra mã yêu cầu, phiên bản và số lượng cơ sở.");
    private static void ValidateId(int id) { if (id <= 0) throw InvalidRequest(); }
}
