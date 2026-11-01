using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IAuditStore
{
    Task<AuditEvent?> FindAssignedAsync(Guid userId, Guid eventId, CancellationToken token);
    Task ReplaceAccessAsync(Guid actorId, Guid eventId, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token);
    Task<IReadOnlyList<AuditEvent>> ReadAssignedAsync(Guid userId, int offset, int limit, CancellationToken token);
}
