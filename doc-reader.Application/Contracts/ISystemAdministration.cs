using doc_reader.Application.DTO.Administration;
namespace doc_reader.Application.Contracts;

public interface IRuntimeSettings
{ Task<SystemSettingsResponse> ReadAsync(CancellationToken token); }
public interface ISystemAdministrationStore
{
    Task RequireAdminAsync(Guid actorId, CancellationToken token);
    Task<SystemSettingsResponse> GetAsync(Guid actorId, CancellationToken token);
    Task<SystemSettingsResponse> SaveAsync(Guid actorId, SaveSystemSettingsRequest request, string requestId, CancellationToken token);
    Task<(int Queued, int Processing)> CountsAsync(Guid actorId, CancellationToken token);
}
public interface ISystemHealth
{ Task<SystemStatusResponse> ReadAsync(CancellationToken token); }
