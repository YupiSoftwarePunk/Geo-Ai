using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;
namespace doc_reader.Infrastructure.Persistence;

public sealed class EfSystemAdministrationStore(ChatDbContext database) : ISystemAdministrationStore
{
    public async Task RequireAdminAsync(Guid actorId, CancellationToken token)
    { if (!await database.Users.AnyAsync(user => user.Id == actorId && user.Role == "admin", token)) throw new ResourceAccessDeniedException(); }
    internal static SystemSettingsResponse Map(SystemSettings settings) => new(settings.MaxFileSizeBytes, settings.ModelTimeoutSeconds, settings.MaxConcurrentJobs);
    public async Task<SystemSettingsResponse> GetAsync(Guid actorId, CancellationToken token)
    { await RequireAdminAsync(actorId, token); var result = Map(await database.Set<SystemSettings>().AsNoTracking().SingleAsync(token)); await RequireAdminAsync(actorId, token); return result; }
    public async Task<SystemSettingsResponse> SaveAsync(Guid actorId, SaveSystemSettingsRequest request, string requestId, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64) throw new ArgumentException("Invalid request identifier.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        var row = await database.Set<SystemSettings>().FromSqlRaw("SELECT * FROM system_settings WHERE \"Id\" = 1 FOR UPDATE").SingleAsync(token);
        await database.Entry(row).ReloadAsync(token);
        var previous = Map(row);
        if (previous != new SystemSettingsResponse(request.MaxFileSizeBytes, request.ModelTimeoutSeconds, request.MaxConcurrentJobs))
        {
            row.MaxFileSizeBytes = request.MaxFileSizeBytes; row.ModelTimeoutSeconds = request.ModelTimeoutSeconds; row.MaxConcurrentJobs = request.MaxConcurrentJobs;
            row.Revision = checked(row.Revision + 1);
            database.AuditEvents.Add(new AuditEvent
            {
                ActorUserId = actorId,
                EntityType = "system_settings",
                EntityId = "1",
                Action = "system_settings.updated",
                RequestId = requestId,
                Changes = JsonSerializer.Serialize(new { Previous = previous, Current = Map(row), row.Revision })
            });
            await database.SaveChangesAsync(token);
        }
        await transaction.CommitAsync(token); return Map(row);
    }
    public async Task<(int Queued, int Processing)> CountsAsync(Guid actorId, CancellationToken token)
    {
        await RequireAdminAsync(actorId, token);
        var counts = await database.ProcessingJobs.Where(job => job.Status == ProcessingJobState.Queued || job.Status == ProcessingJobState.Processing)
            .GroupBy(job => job.Status).Select(group => new { Status = group.Key, Count = group.Count() }).ToArrayAsync(token);
        return (counts.SingleOrDefault(item => item.Status == ProcessingJobState.Queued)?.Count ?? 0,
            counts.SingleOrDefault(item => item.Status == ProcessingJobState.Processing)?.Count ?? 0);
    }
}
public sealed class RuntimeSettings(IServiceScopeFactory scopes) : IRuntimeSettings
{
    public async Task<SystemSettingsResponse> ReadAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        return EfSystemAdministrationStore.Map(await scope.ServiceProvider.GetRequiredService<ChatDbContext>().Set<SystemSettings>().AsNoTracking().SingleAsync(token));
    }
}
