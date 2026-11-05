using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using Xunit;

namespace doc_reader.Tests;

public sealed class AccessAssignmentServiceTests
{
    public static IEnumerable<object[]> InvalidAssignments() =>
        from operation in new[] { "agent", "source" }
        from field in new[] { "actor", "resource", "null-users", "null-groups", "empty-user", "empty-group", "request", "long-request" }
        select new object[] { operation, field };

    [Theory]
    [MemberData(nameof(InvalidAssignments))]
    public async Task InvalidAssignmentNeverReachesStore(string operation, string field)
    {
        var store = new RecordingStore();
        var actor = field == "actor" ? Guid.Empty : Guid.NewGuid();
        var resource = field == "resource" ? Guid.Empty : Guid.NewGuid();
        Guid[]? users = field == "null-users" ? null : field == "empty-user" ? [Guid.Empty] : [];
        Guid[]? groups = field == "null-groups" ? null : field == "empty-group" ? [Guid.Empty] : [];
        var request = field == "request" ? " " : field == "long-request" ? new string('x', 65) : "test";
        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            if (operation == "agent") await new AgentConfigurationService(store).ReplaceAccessAsync(actor, resource, users!, groups!, request, default);
            else await new KnowledgeSourceService(store).ReplaceAccessAsync(actor, resource, users!, groups!, request, default);
        });
        Assert.Equal(0, store.Calls);
    }

    [Theory]
    [InlineData("agent")]
    [InlineData("source")]
    public async Task InvalidExpectedAssignmentNeverReachesStore(string operation)
    {
        var store = new RecordingStore();
        foreach (var expected in new[]
        {
            new AccessAssignmentState(null!, []), new AccessAssignmentState([], null!),
            new AccessAssignmentState([Guid.Empty], []), new AccessAssignmentState([], [Guid.Empty])
        })
        {
            await Assert.ThrowsAsync<ArgumentException>(async () =>
            {
                if (operation == "agent") await new AgentConfigurationService(store).ReplaceAccessAsync(Guid.NewGuid(), Guid.NewGuid(), [], [], "test", default, expected);
                else await new KnowledgeSourceService(store).ReplaceAccessAsync(Guid.NewGuid(), Guid.NewGuid(), [], [], "test", default, expected);
            });
        }
        Assert.Equal(0, store.Calls);
    }

    [Theory]
    [InlineData("actor")]
    [InlineData("source")]
    [InlineData("name")]
    [InlineData("description")]
    [InlineData("request")]
    [InlineData("long-request")]
    public async Task InvalidMaintenanceNeverReachesStore(string field)
    {
        var store = new RecordingStore();
        await Assert.ThrowsAsync<ArgumentException>(() => new KnowledgeSourceService(store).UpdateAsync(
            field == "actor" ? Guid.Empty : Guid.NewGuid(), field == "source" ? Guid.Empty : Guid.NewGuid(),
            field == "name" ? " " : "source", field == "description" ? null! : "description", true,
            field == "request" ? " " : field == "long-request" ? new string('x', 65) : "test", default));
        Assert.Equal(0, store.Calls);
    }

    [Theory]
    [InlineData("agent")]
    [InlineData("source")]
    public async Task AssignmentsDeduplicateAndAllowEmptyAccess(string operation)
    {
        var store = new RecordingStore();
        var user = Guid.NewGuid(); var group = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        async Task ReplaceAsync(Guid[] users, Guid[] groups)
        {
            if (operation == "agent") await new AgentConfigurationService(store).ReplaceAccessAsync(user, group, users, groups, "request", cancellation.Token);
            else await new KnowledgeSourceService(store).ReplaceAccessAsync(user, group, users, groups, "request", cancellation.Token);
        }
        await ReplaceAsync([user, user], [group, group]);
        Assert.Equal(new[] { user }, store.Users); Assert.Equal(new[] { group }, store.Groups);
        Assert.Equal((user, group, "request", cancellation.Token), store.Context);
        await ReplaceAsync([], []);
        Assert.Empty(store.Users); Assert.Empty(store.Groups);
    }

    [Fact]
    public async Task MaintenanceNormalizesNameWithoutAcceptingAccessFields()
    {
        var store = new RecordingStore();
        var result = await new KnowledgeSourceService(store).UpdateAsync(Guid.NewGuid(), Guid.NewGuid(), " source ", "description", false, "request", default);
        Assert.Equal("source", result.Name);
        Assert.Equal("description", result.Description);
        Assert.False(result.IsEnabled);
        Assert.Equal(1, store.Calls);
    }

    private sealed class RecordingStore : IAgentConfigurationStore, IKnowledgeSourceStore
    {
        public Task<IReadOnlyList<KnowledgeSource>> ListManagedAsync(Guid actorId, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
        public Task<KnowledgeSource?> FindManagedAsync(Guid actorId, Guid sourceId, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<doc_reader.Application.DTO.Agents.AgentResponse>> ListAvailableAsync(Guid userId, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<AgentVersion>> ListForAdministrationAsync(Guid actorId, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
        public Task<AgentVersion?> FindForAdministrationAsync(Guid actorId, Guid agentId, Guid? versionId, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<AgentVersion>?> ListVersionsAsync(Guid actorId, Guid agentId, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(Guid actorId, Guid agentId, string requestId, CancellationToken token) => throw new NotSupportedException();
        public int Calls { get; private set; }
        public IReadOnlyCollection<Guid> Users { get; private set; } = [];
        public IReadOnlyCollection<Guid> Groups { get; private set; } = [];
        public (Guid, Guid, string, CancellationToken) Context { get; private set; }
        private void Record(Guid actor, Guid resource, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string request, CancellationToken token)
        { Calls++; Users = users; Groups = groups; Context = (actor, resource, request, token); }
        Task<AgentVersion> IAgentConfigurationStore.ReplaceAccessAsync(Guid actorId, Guid agentId, IReadOnlyCollection<Guid> users,
            IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess)
        { Record(actorId, agentId, users, groups, requestId, token); return Task.FromResult(new AgentVersion()); }
        Task IKnowledgeSourceStore.ReplaceAccessAsync(Guid actorId, Guid sourceId, IReadOnlyCollection<Guid> users,
            IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess)
        { Record(actorId, sourceId, users, groups, requestId, token); return Task.CompletedTask; }
        public Task<KnowledgeSource> UpdateAsync(Guid actorId, Guid sourceId, string name, string description, bool enabled, string requestId, CancellationToken token)
        { Calls++; return Task.FromResult(new KnowledgeSource { Name = name, Description = description, IsEnabled = enabled }); }
        public Task<AgentVersion> SaveAsync(Guid actorId, Guid? agentId, AgentVersion configuration, string requestId, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<AgentVersion>> GetVersionsAsync(Guid actorId, Guid agentId, CancellationToken token) => throw new NotSupportedException();
        public Task<AgentVersion?> GetAvailableAsync(Guid userId, Guid agentId, CancellationToken token) => throw new NotSupportedException();
        public Task<KnowledgeSource> SaveAsync(Guid actorId, Guid? sourceId, string name, string description, bool enabled,
            IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token) => throw new NotSupportedException();
        public Task<bool> CanManageAsync(Guid userId, Guid sourceId, CancellationToken token) => throw new NotSupportedException();
    }
}
