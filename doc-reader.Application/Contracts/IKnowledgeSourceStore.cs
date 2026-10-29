using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IKnowledgeSourceStore
{
    Task ReplaceAccessAsync(Guid actorId, Guid sourceId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token);
    Task<KnowledgeSource> UpdateAsync(Guid actorId, Guid sourceId, string name, string description, bool enabled,
        string requestId, CancellationToken token);
    Task<KnowledgeSource> SaveAsync(Guid actorId, Guid? sourceId, string name, string description, bool enabled,
        IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token);
    Task<bool> CanManageAsync(Guid userId, Guid sourceId, CancellationToken token);
}
