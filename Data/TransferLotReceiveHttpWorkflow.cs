using System.Security.Claims;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public interface ITransferLotReceiveWorkflow
{
    Task<TransferLotReceiveDraftPreview> PreviewAsync(ClaimsPrincipal user, int transferId, CancellationToken ct);
    Task<TransferLotReceiveDraftResult> SaveAsync(ClaimsPrincipal user, int transferId, TransferLotReceiveSaveRequest request, CancellationToken ct);
    Task<TransferLotReceivePostingResult> PostAsync(ClaimsPrincipal user, int transferId, Guid requestId, CancellationToken ct);
    Task<TransferLotReceiveRequestStatus> GetStatusAsync(ClaimsPrincipal user, int transferId, Guid requestId, CancellationToken ct);
}

/// <summary>Thin HTTP boundary; all current scope, snapshot, replay and posting checks stay in the existing adapter.</summary>
public sealed class TransferLotReceiveHttpWorkflow(TransferLotReceiveDraftService service) : ITransferLotReceiveWorkflow
{
    public Task<TransferLotReceiveDraftPreview> PreviewAsync(ClaimsPrincipal user, int transferId, CancellationToken ct) => service.PreviewAsync(user, transferId, ct);
    public Task<TransferLotReceiveDraftResult> SaveAsync(ClaimsPrincipal user, int transferId, TransferLotReceiveSaveRequest request, CancellationToken ct) =>
        service.SaveAsync(user, request.RequestId, transferId, request.ExpectedRevision, request.SourceVersion, request.PolicyVersion,
            request.WarehouseDate, request.DomainNative(), request.DomainLots(), request.Note, ct);
    public Task<TransferLotReceivePostingResult> PostAsync(ClaimsPrincipal user, int transferId, Guid requestId, CancellationToken ct) => service.PostAsync(user, requestId, transferId, ct);
    public Task<TransferLotReceiveRequestStatus> GetStatusAsync(ClaimsPrincipal user, int transferId, Guid requestId, CancellationToken ct) => service.GetStatusAsync(user, requestId, transferId, ct);
}

public static class TransferLotReceiveHttpRegistration
{
    public static IServiceCollection AddTransferLotReceiveHttp(this IServiceCollection services)
    {
        services.AddScoped<TransferLotReceiveDraftService>();
        services.AddScoped<TransferLotReceiveHttpGate>();
        services.AddScoped<ITransferLotReceiveWorkflow, TransferLotReceiveHttpWorkflow>();
        return services;
    }
}
