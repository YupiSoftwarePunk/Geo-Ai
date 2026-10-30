using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IAgentMessageStore
{
    Task<AgentConversation?> FindExecutableAsync(Guid ownerId, Guid chatId, CancellationToken token);
    Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid ownerId, Guid chatId, long excludedId, int limit, CancellationToken token);
    void AddMessages(params ChatMessage[] messages);
    Task SaveAsync(CancellationToken token);
}
