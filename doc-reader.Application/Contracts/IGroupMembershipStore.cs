using doc_reader.Application.DTO.Administration;

namespace doc_reader.Application.Contracts;

public interface IGroupMembershipStore
{
    Task<GroupResponse?> FindGroupAsync(Guid actorId, Guid groupId, CancellationToken token);
    Task<IReadOnlyList<Guid>> ReplaceMembersAsync(Guid actorId, Guid groupId, IReadOnlyCollection<Guid> userIds,
        string requestId, CancellationToken token, IReadOnlyCollection<Guid>? expectedMembers = null);
}
