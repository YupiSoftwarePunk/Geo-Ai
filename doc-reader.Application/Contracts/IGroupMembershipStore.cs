namespace doc_reader.Application.Contracts;

public interface IGroupMembershipStore
{
    Task<IReadOnlyList<Guid>> ReplaceMembersAsync(Guid actorId, Guid groupId, IReadOnlyCollection<Guid> userIds,
        string requestId, CancellationToken token);
}
