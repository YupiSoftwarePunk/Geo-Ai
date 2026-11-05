using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;

namespace doc_reader.Application.Services;

public sealed class GroupMembershipService(IGroupMembershipStore store)
{
    public Task<GroupResponse?> FindGroupAsync(Guid actorId, Guid groupId, CancellationToken token) => store.FindGroupAsync(actorId, groupId, token);
    public Task<IReadOnlyList<Guid>> ReplaceMembersAsync(Guid actorId, Guid groupId, IReadOnlyCollection<Guid> userIds,
        string requestId, CancellationToken token, IReadOnlyCollection<Guid>? expectedMembers = null)
    {
        if (actorId == Guid.Empty || groupId == Guid.Empty || userIds is null || userIds.Any(id => id == Guid.Empty) ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64 || expectedMembers?.Any(id => id == Guid.Empty) == true)
            throw new ArgumentException("Invalid group membership command.");
        return store.ReplaceMembersAsync(actorId, groupId, userIds.Distinct().Order().ToArray(), requestId, token, expectedMembers);
    }
}
