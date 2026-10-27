using doc_reader.Application.Contracts;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Services;

public sealed class KnowledgeSourceService(IKnowledgeSourceStore store)
{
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
