using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using Xunit;

namespace doc_reader.Tests;

public sealed class GroupMembershipServiceTests
{
    [Theory]
    [InlineData("actor")]
    [InlineData("group")]
    [InlineData("null-members")]
    [InlineData("empty-id")]
    [InlineData("blank-request")]
    [InlineData("long-request")]
    [InlineData("expected-empty-id")]
    public async Task InvalidCommandDoesNotReachPersistence(string invalid)
    {
        var store = new RecordingStore();
        await Assert.ThrowsAsync<ArgumentException>(() => new GroupMembershipService(store).ReplaceMembersAsync(
            invalid == "actor" ? Guid.Empty : Guid.NewGuid(), invalid == "group" ? Guid.Empty : Guid.NewGuid(),
            invalid == "null-members" ? null! : invalid == "empty-id" ? [Guid.Empty] : [],
            invalid == "blank-request" ? " " : invalid == "long-request" ? new string('x', 65) : "test", default, invalid == "expected-empty-id" ? [Guid.Empty] : null));
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task CommandNormalizesMembersAndAllowsClearingTheGroup()
    {
        var store = new RecordingStore();
        var service = new GroupMembershipService(store);
        var actor = Guid.NewGuid(); var group = Guid.NewGuid();
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var result = await service.ReplaceMembersAsync(actor, group, [second, first, second], "request", cancellation.Token);
        Assert.Equal(new[] { first, second }.Order(), result);
        Assert.Equal(actor, store.Actor); Assert.Equal(group, store.Group);
        Assert.Equal("request", store.RequestId); Assert.Equal(cancellation.Token, store.Token);
        Assert.Empty(await service.ReplaceMembersAsync(actor, group, [], "clear", default));
    }

    private sealed class RecordingStore : IGroupMembershipStore
    {
        public Task<doc_reader.Application.DTO.Administration.GroupResponse?> FindGroupAsync(Guid actorId, Guid groupId, CancellationToken token) => throw new NotSupportedException();
        public int Calls { get; private set; }
        public Guid Actor { get; private set; }
        public Guid Group { get; private set; }
        public string? RequestId { get; private set; }
        public CancellationToken Token { get; private set; }
        public Task<IReadOnlyList<Guid>> ReplaceMembersAsync(Guid actorId, Guid groupId, IReadOnlyCollection<Guid> userIds,
            string requestId, CancellationToken token, IReadOnlyCollection<Guid>? expectedMembers = null)
        {
            Calls++; Actor = actorId; Group = groupId; RequestId = requestId; Token = token;
            return Task.FromResult<IReadOnlyList<Guid>>(userIds.ToArray());
        }
    }
}
