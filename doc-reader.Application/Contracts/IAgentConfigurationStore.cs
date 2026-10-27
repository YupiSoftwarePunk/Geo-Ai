using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IAgentConfigurationStore
{
    Task<AgentVersion> SaveAsync(Guid actorId, Guid? agentId, AgentVersion configuration, string requestId, CancellationToken token);
    Task<IReadOnlyList<AgentVersion>> GetVersionsAsync(Guid actorId, Guid agentId, CancellationToken token);
    Task<AgentVersion?> GetAvailableAsync(Guid userId, Guid agentId, CancellationToken token);
}
