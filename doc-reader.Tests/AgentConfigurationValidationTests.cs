using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using Xunit;

namespace doc_reader.Tests;

public sealed class AgentConfigurationValidationTests
{
    public static IEnumerable<object[]> InvalidConfigurations()
    {
        var request = PostgresAgentConfigurationTests.Request([], [], []);
        yield return [request with { Name = " " }];
        yield return [request with { Status = (AgentStatus)99 }];
        yield return [request with { Model = request.Model with { Model = " " } }];
        yield return [request with { Model = request.Model with { ContextTokens = 0 } }];
        yield return [request with { Model = request.Model with { MaxOutputTokens = -1 } }];
        yield return [request with { Model = request.Model with { Temperature = -0.1 } }];
        yield return [request with { Model = request.Model with { Temperature = double.NaN } }];
        yield return [request with { Model = request.Model with { Temperature = double.PositiveInfinity } }];
        yield return [request with { Access = new([Guid.Empty], []) }];
        yield return [request with { KnowledgeSourceIds = [Guid.Empty] }];
        yield return [request with { AllowedTools = [" "] }];
        yield return [request with { ResponseFormat = "" }];
    }

    [Theory]
    [MemberData(nameof(InvalidConfigurations))]
    public async Task InvalidSettingsNeverReachPersistence(SaveAgentRequest request)
    {
        var store = new RecordingStore();
        await Assert.ThrowsAsync<ArgumentException>(() => new AgentConfigurationService(store)
            .SaveAsync(Guid.NewGuid(), null, request, "validation-test", default));
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task SnapshotsDeduplicateAssignmentsAndKeepUnspecifiedLimitsUnspecified()
    {
        var store = new RecordingStore();
        var user = Guid.NewGuid(); var group = Guid.NewGuid(); var source = Guid.NewGuid();
        var request = PostgresAgentConfigurationTests.Request([user, user], [group, group], [source, source]) with { Model = new("model", null, null, null) };
        var result = await new AgentConfigurationService(store).SaveAsync(Guid.NewGuid(), null, request, "test", default);
        Assert.Equal(new[] { user }, result.UserIds);
        Assert.Equal(new[] { group }, result.GroupIds);
        Assert.Single(result.KnowledgeSources);
        Assert.Equal(new[] { "calculator" }, result.AllowedTools);
        Assert.Null(result.ContextTokens); Assert.Null(result.Temperature); Assert.Null(result.MaxOutputTokens);
    }

    private sealed class RecordingStore : IAgentConfigurationStore
    {
        public Task<AgentVersion> ReplaceAccessAsync(Guid actorId, Guid agentId, IReadOnlyCollection<Guid> users,
            IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null) => throw new NotSupportedException();
        public Task<IReadOnlyList<AgentVersion>> ListForAdministrationAsync(Guid actorId, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
        public Task<AgentVersion?> FindForAdministrationAsync(Guid actorId, Guid agentId, Guid? versionId, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<AgentVersion>?> ListVersionsAsync(Guid actorId, Guid agentId, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(Guid actorId, Guid agentId, string requestId, CancellationToken token) => throw new NotSupportedException();
        public int Calls { get; private set; }
        public Task<AgentVersion> SaveAsync(Guid actorId, Guid? agentId, AgentVersion configuration, string requestId, CancellationToken token)
        { Calls++; return Task.FromResult(configuration); }
        public Task<IReadOnlyList<AgentVersion>> GetVersionsAsync(Guid actorId, Guid agentId, CancellationToken token) => throw new NotSupportedException();
        public Task<AgentVersion?> GetAvailableAsync(Guid userId, Guid agentId, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<doc_reader.Application.DTO.Agents.AgentResponse>> ListAvailableAsync(Guid userId, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
    }
}
