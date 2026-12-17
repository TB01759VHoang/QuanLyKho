using System.Security.Claims;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public interface ITransferLotSourceWorkflow
{
    Task<TransferLotDraftPreview> PreviewAsync(ClaimsPrincipal user, int transferId, CancellationToken ct);
    Task<TransferLotDraftResult> SaveAsync(ClaimsPrincipal user, int transferId, TransferLotSourceSaveRequest request, CancellationToken ct);
    Task<TransferLotSourcePostingResult> PostAsync(ClaimsPrincipal user, int transferId, Guid requestId, CancellationToken ct);
    Task<TransferLotSourceRequestStatus> GetStatusAsync(ClaimsPrincipal user, int transferId, Guid requestId, CancellationToken ct);
}

/// <summary>The existing source adapter owns current SQL scope, immutable intent, transaction and replay checks.</summary>
public sealed class TransferLotSourceHttpWorkflow(TransferLotDraftService service) : ITransferLotSourceWorkflow
{
    public Task<TransferLotDraftPreview> PreviewAsync(ClaimsPrincipal user, int transferId, CancellationToken ct) => service.PreviewAsync(user, transferId, ct);
    public Task<TransferLotDraftResult> SaveAsync(ClaimsPrincipal user, int transferId, TransferLotSourceSaveRequest request, CancellationToken ct) =>
        service.SaveAsync(user, request.RequestId, request.DomainMode(), transferId, request.ExpectedRevision, request.SourceVersion,
            request.PolicyVersion, request.WarehouseDate, request.DomainLots(), ct);
    public Task<TransferLotSourcePostingResult> PostAsync(ClaimsPrincipal user, int transferId, Guid requestId, CancellationToken ct) => service.PostAsync(user, requestId, transferId, ct);
    public Task<TransferLotSourceRequestStatus> GetStatusAsync(ClaimsPrincipal user, int transferId, Guid requestId, CancellationToken ct) => service.GetStatusAsync(user, requestId, transferId, ct);
}

public static class TransferLotSourceHttpRegistration
{
    public static IServiceCollection AddTransferLotSourceHttp(this IServiceCollection services)
    {
        services.AddScoped<TransferLotDraftService>();
        services.AddScoped<TransferLotSourceHttpGate>();
        services.AddScoped<ITransferLotSourceWorkflow, TransferLotSourceHttpWorkflow>();
        return services;
    }
}
