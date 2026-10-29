using doc_reader.Application.Contracts;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Services;

public sealed class KnowledgeSourceService(IKnowledgeSourceStore store)
{
    public Task ReplaceAccessAsync(Guid actorId, Guid sourceId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || sourceId == Guid.Empty || users is null || groups is null ||
            users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid knowledge source assignment.");
        return store.ReplaceAccessAsync(actorId, sourceId, users.Distinct().Order().ToArray(), groups.Distinct().Order().ToArray(), requestId, token);
    }

    public Task<KnowledgeSource> UpdateAsync(Guid actorId, Guid sourceId, string name, string description, bool enabled,
        string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || sourceId == Guid.Empty || string.IsNullOrWhiteSpace(name) || description is null ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid knowledge source update.");
        return store.UpdateAsync(actorId, sourceId, name.Trim(), description, enabled, requestId, token);
    }

    public Task<KnowledgeSource> SaveAsync(Guid actorId, Guid? sourceId, string name, string description, bool enabled,
        IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || sourceId == Guid.Empty || string.IsNullOrWhiteSpace(name) || description is null ||
            users is null || groups is null || users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid knowledge source configuration.");
        return store.SaveAsync(actorId, sourceId, name.Trim(), description, enabled, users.Distinct().Order().ToArray(),
            groups.Distinct().Order().ToArray(), requestId, token);
    }
}
