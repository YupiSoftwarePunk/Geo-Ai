using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IAuditStore
{
    Task<AuditEvent?> FindAssignedAsync(Guid userId, Guid eventId, CancellationToken token);
    Task ReplaceAccessAsync(Guid actorId, Guid eventId, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null);
    Task<IReadOnlyList<AuditEvent>> ReadAssignedAsync(Guid userId, int offset, int limit, CancellationToken token);
    Task<IReadOnlyList<AuditEvent>> ReadAssignedFilteredAsync(Guid userId, int offset, int limit, AuditEventFilter filter, CancellationToken token) =>
        filter.IsEmpty ? ReadAssignedAsync(userId, offset, limit, token) : throw new NotSupportedException("Audit filtering is not configured.");
}
