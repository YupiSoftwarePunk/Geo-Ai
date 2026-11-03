using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
namespace doc_reader.Application.Services;

public sealed class SystemAdministrationService(ISystemAdministrationStore store, ISystemHealth health)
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
        await store.RequireAdminAsync(actorId, token);
        var result = await health.ReadAsync(token);
        var counts = await store.CountsAsync(actorId, token);
        await store.RequireAdminAsync(actorId, token);
        return result with { QueuedJobs = counts.Queued, ProcessingJobs = counts.Processing };
    }
}
