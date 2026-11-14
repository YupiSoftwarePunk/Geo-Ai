using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Options;
namespace doc_reader.Application.Services;

public sealed class SystemAdministrationService(ISystemAdministrationStore store, ISystemHealth health, SystemStatusOptions statusOptions)
{
    public Task<SystemSettingsResponse> GetAsync(Guid actorId, CancellationToken token) => store.GetAsync(actorId, token);
    public Task<SystemSettingsResponse> SaveAsync(Guid actorId, SaveSystemSettingsRequest request, string requestId, CancellationToken token)
    {
        if (request.MaxFileSizeBytes is < 1 || request.ModelTimeoutSeconds is < 1 or > int.MaxValue / 1000 || request.MaxConcurrentJobs is < 1)
            throw new ArgumentException("Invalid system settings.");
        return store.SaveAsync(actorId, request, requestId, token);
    }
    public async Task<SystemStatusResponse> StatusAsync(Guid actorId, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(statusOptions.Timeout);
        var bounded = deadline.Token;
        await store.RequireAdminAsync(actorId, bounded).WaitAsync(bounded);
        var result = await health.ReadAsync(bounded).WaitAsync(bounded);
        var counts = await store.CountsAsync(actorId, bounded).WaitAsync(bounded);
        await store.RequireAdminAsync(actorId, bounded).WaitAsync(bounded);
        return result with { QueuedJobs = counts.Queued, ProcessingJobs = counts.Processing };
    }
}
