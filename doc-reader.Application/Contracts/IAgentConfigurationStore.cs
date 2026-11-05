using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Application.DTO.Agents;

namespace doc_reader.Application.Contracts;

public interface IAgentConfigurationStore
{
    Task<IReadOnlyList<AgentVersion>> ListForAdministrationAsync(Guid actorId, int offset, int limit, CancellationToken token);
    Task<AgentVersion?> FindForAdministrationAsync(Guid actorId, Guid agentId, Guid? versionId, CancellationToken token);
    Task<IReadOnlyList<AgentVersion>?> ListVersionsAsync(Guid actorId, Guid agentId, int offset, int limit, CancellationToken token);
    Task<bool> DeleteAsync(Guid actorId, Guid agentId, string requestId, CancellationToken token);
    Task<AgentVersion> ReplaceAccessAsync(Guid actorId, Guid agentId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null);
    Task<AgentVersion> SaveAsync(Guid actorId, Guid? agentId, AgentVersion configuration, string requestId, CancellationToken token);
    Task<IReadOnlyList<AgentVersion>> GetVersionsAsync(Guid actorId, Guid agentId, CancellationToken token);
    Task<AgentVersion?> GetAvailableAsync(Guid userId, Guid agentId, CancellationToken token);
    Task<IReadOnlyList<AgentResponse>> ListAvailableAsync(Guid userId, int offset, int limit, CancellationToken token);
}
