using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Domain.Entities;

namespace doc_reader.Tests;

internal sealed class EmptyAgentStore : IAgentConfigurationStore, IAgentChatStore, IAgentMessageStore
{
    public Task<doc_reader.Application.Models.AgentConversation?> FindExecutableAsync(Guid ownerId, Guid chatId, CancellationToken token) => Task.FromResult<doc_reader.Application.Models.AgentConversation?>(null);
    public Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid ownerId, Guid chatId, long excludedId, int limit, CancellationToken token) => throw new NotSupportedException();
    public void AddMessages(params ChatMessage[] messages) => throw new NotSupportedException();
    public Task SaveAsync(CancellationToken token) => throw new NotSupportedException();
    public Task<IReadOnlyList<AgentVersion>> ListForAdministrationAsync(Guid actorId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<AgentVersion>>([]);
    public Task<AgentVersion?> FindForAdministrationAsync(Guid actorId, Guid agentId, Guid? versionId, CancellationToken token) => Task.FromResult<AgentVersion?>(null);
    public Task<IReadOnlyList<AgentVersion>?> ListVersionsAsync(Guid actorId, Guid agentId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<AgentVersion>?>(null);
    public Task<bool> DeleteAsync(Guid actorId, Guid agentId, string requestId, CancellationToken token) => Task.FromResult(false);
    public Task<IReadOnlyList<AgentResponse>> ListAvailableAsync(Guid userId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<AgentResponse>>([]);
    public Task<AgentVersion?> GetAvailableAsync(Guid userId, Guid agentId, CancellationToken token) => Task.FromResult<AgentVersion?>(null);
    public Task<Chat?> CreateAsync(Guid ownerId, Guid agentId, string title, CancellationToken token) => Task.FromResult<Chat?>(null);
    public Task<IReadOnlyList<Chat>> ListAsync(Guid ownerId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<Chat>>([]);
    public Task<Chat?> FindAsync(Guid ownerId, Guid chatId, CancellationToken token) => Task.FromResult<Chat?>(null);
    public Task<Chat?> RenameAsync(Guid ownerId, Guid chatId, string title, CancellationToken token) => Task.FromResult<Chat?>(null);
    public Task<bool> DeleteAsync(Guid ownerId, Guid chatId, CancellationToken token) => Task.FromResult(false);
    public Task<IReadOnlyList<ChatMessage>?> GetMessagesAsync(Guid ownerId, Guid chatId, long? beforeId, int? limit, CancellationToken token) => Task.FromResult<IReadOnlyList<ChatMessage>?>(null);
    public Task<AgentVersion> SaveAsync(Guid actorId, Guid? agentId, AgentVersion configuration, string requestId, CancellationToken token) => throw new NotSupportedException();
    public Task<AgentVersion> ReplaceAccessAsync(Guid actorId, Guid agentId, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null) => throw new NotSupportedException();
    public Task<IReadOnlyList<AgentVersion>> GetVersionsAsync(Guid actorId, Guid agentId, CancellationToken token) => throw new NotSupportedException();
}
