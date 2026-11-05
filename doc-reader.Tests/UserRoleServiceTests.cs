using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using Xunit;

namespace doc_reader.Tests;

public sealed class UserRoleServiceTests
{
    [Theory]
    [InlineData("actor")]
    [InlineData("user")]
    [InlineData("unknown-role")]
    [InlineData("null-role")]
    [InlineData("uppercase-role")]
    [InlineData("blank-request")]
    [InlineData("long-request")]
    [InlineData("expected-role")]
    public async Task InvalidCommandNeverReachesStore(string invalid)
    {
        var store = new RecordingStore();
        await Assert.ThrowsAsync<ArgumentException>(() => new UserRoleService(store).ChangeRoleAsync(
            invalid == "actor" ? Guid.Empty : Guid.NewGuid(), invalid == "user" ? Guid.Empty : Guid.NewGuid(),
            invalid == "unknown-role" ? "owner" : invalid == "null-role" ? null! : invalid == "uppercase-role" ? "ADMIN" : "user",
            invalid == "blank-request" ? " " : invalid == "long-request" ? new string('x', 65) : "test", default, invalid == "expected-role" ? "owner" : null));
        Assert.Equal(0, store.Calls);
    }

    [Theory]
    [InlineData(ChangeUserRoleResult.Changed)]
    [InlineData(ChangeUserRoleResult.Unchanged)]
    [InlineData(ChangeUserRoleResult.NotFound)]
    [InlineData(ChangeUserRoleResult.LastAdministrator)]
    public async Task CommandPreservesContextAndStoreResult(ChangeUserRoleResult result)
    {
        var store = new RecordingStore { Result = result };
        var actor = Guid.NewGuid(); var user = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        Assert.Equal(result, await new UserRoleService(store).ChangeRoleAsync(actor, user, "department_head", "request", cancellation.Token));
        Assert.Equal((actor, user, "department_head", "request", cancellation.Token), store.Command);
        Assert.Equal(1, store.Calls);
    }

    private sealed class RecordingStore : IUserRoleStore
    {
        public Task<doc_reader.Application.DTO.Accounts.UserResponse?> FindUserAsync(Guid actorId, Guid userId, CancellationToken token) => throw new NotSupportedException();
        public int Calls { get; private set; }
        public ChangeUserRoleResult Result { get; init; }
        public (Guid, Guid, string, string, CancellationToken) Command { get; private set; }
        public Task<ChangeUserRoleResult> ChangeRoleAsync(Guid actorId, Guid userId, string role, string requestId, CancellationToken token, string? expectedRole = null)
        {
            Calls++; Command = (actorId, userId, role, requestId, token);
            return Task.FromResult(Result);
        }
    }
}
