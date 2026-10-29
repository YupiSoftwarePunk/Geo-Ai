using doc_reader.Application.Contracts;

namespace doc_reader.Application.Services;

public sealed class GroupMembershipService(IGroupMembershipStore store)
{
    public Task<IReadOnlyList<Guid>> ReplaceMembersAsync(Guid actorId, Guid groupId, IReadOnlyCollection<Guid> userIds,
        string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || groupId == Guid.Empty || userIds is null || userIds.Any(id => id == Guid.Empty) ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid group membership command.");
        return store.ReplaceMembersAsync(actorId, groupId, userIds.Distinct().Order().ToArray(), requestId, token);
    }
}
