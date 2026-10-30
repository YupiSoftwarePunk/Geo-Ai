using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Domain.Entities;

namespace doc_reader.Tests;

internal sealed class EmptyAgentStore : IAgentConfigurationStore, IAgentChatStore
{
    public Task<IReadOnlyList<AgentResponse>> ListAvailableAsync(Guid userId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<AgentResponse>>([]);
    public Task<AgentVersion?> GetAvailableAsync(Guid userId, Guid agentId, CancellationToken token) => Task.FromResult<AgentVersion?>(null);
    public Task<Chat?> CreateAsync(Guid ownerId, Guid agentId, string title, CancellationToken token) => Task.FromResult<Chat?>(null);
    public Task<AgentVersion> SaveAsync(Guid actorId, Guid? agentId, AgentVersion configuration, string requestId, CancellationToken token) => throw new NotSupportedException();
    public Task<AgentVersion> ReplaceAccessAsync(Guid actorId, Guid agentId, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token) => throw new NotSupportedException();
    public Task<IReadOnlyList<AgentVersion>> GetVersionsAsync(Guid actorId, Guid agentId, CancellationToken token) => throw new NotSupportedException();
}
