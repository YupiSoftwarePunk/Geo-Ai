using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Exceptions;
namespace doc_reader.Tests;

internal sealed class EmptySystemAdministration : ISystemAdministrationStore, IRuntimeSettings, ISystemHealth
{
    public Task RequireAdminAsync(Guid id, CancellationToken token) => Task.CompletedTask;
    public Task<SystemSettingsResponse> ReadAsync(CancellationToken token) => Task.FromResult(new SystemSettingsResponse(null, null, null));
    public Task<SystemSettingsResponse> GetAsync(Guid id, CancellationToken token) => ReadAsync(token);
    public Task<SystemSettingsResponse> SaveAsync(Guid id, SaveSystemSettingsRequest request, string requestId, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task<(int Queued, int Processing)> CountsAsync(Guid id, CancellationToken token) => Task.FromResult((0, 0));
    Task<SystemStatusResponse> ISystemHealth.ReadAsync(CancellationToken token) => Task.FromResult(new SystemStatusResponse("healthy", "unknown", "unknown", "unknown", null, null));
}
