using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;

namespace doc_reader.Application.Services;

public sealed class AuditService(IAuditStore store)
{
    public async Task<AccessPolicy> ReplaceAccessAsync(Guid actorId, Guid eventId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || eventId == Guid.Empty || users is null || groups is null ||
            users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid audit assignment.");
        var access = new AccessPolicy(users.Distinct().Order().ToArray(), groups.Distinct().Order().ToArray());
        await store.ReplaceAccessAsync(actorId, eventId, access.UserIds, access.GroupIds, requestId, token);
        return access;
    }
}
