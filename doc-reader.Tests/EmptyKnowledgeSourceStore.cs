using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Domain.Entities;

namespace doc_reader.Tests;

internal sealed class EmptyKnowledgeSourceStore : IKnowledgeSourceStore
{
    public Task<IReadOnlyList<KnowledgeSource>> ListManagedAsync(Guid actorId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<KnowledgeSource>>([]);
    public Task<KnowledgeSource?> FindManagedAsync(Guid actorId, Guid sourceId, CancellationToken token) => Task.FromResult<KnowledgeSource?>(null);
    public Task<bool> DeleteAsync(Guid actorId, Guid sourceId, string requestId, CancellationToken token) => Task.FromResult(false);
    public Task ReplaceAccessAsync(Guid actorId, Guid sourceId, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null) => throw new NotSupportedException();
    public Task<KnowledgeSource> UpdateAsync(Guid actorId, Guid sourceId, string name, string description, bool enabled, string requestId, CancellationToken token) => throw new KeyNotFoundException();
    public Task<KnowledgeSource> SaveAsync(Guid actorId, Guid? sourceId, string name, string description, bool enabled, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token) => throw new NotSupportedException();
    public Task<bool> CanManageAsync(Guid userId, Guid sourceId, CancellationToken token) => Task.FromResult(false);
}
