using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Domain.Entities;
namespace doc_reader.Tests;

internal sealed class EmptyAuditStore : IAuditStore
{
    public Task<AuditEvent?> FindAssignedAsync(Guid userId, Guid eventId, CancellationToken token) => Task.FromResult<AuditEvent?>(null);
    public Task<IReadOnlyList<AuditEvent>> ReadAssignedAsync(Guid userId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<AuditEvent>>([]);
    public Task ReplaceAccessAsync(Guid actorId, Guid eventId, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null) => throw new NotSupportedException();
}
