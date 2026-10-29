using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IAgentConfigurationStore
{
    Task<AgentVersion> ReplaceAccessAsync(Guid actorId, Guid agentId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token);
    Task<AgentVersion> SaveAsync(Guid actorId, Guid? agentId, AgentVersion configuration, string requestId, CancellationToken token);
    Task<IReadOnlyList<AgentVersion>> GetVersionsAsync(Guid actorId, Guid agentId, CancellationToken token);
    Task<AgentVersion?> GetAvailableAsync(Guid userId, Guid agentId, CancellationToken token);
}
