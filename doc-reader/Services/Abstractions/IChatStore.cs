using doc_reader.Contracts;
using doc_reader.Data.Entities;

namespace doc_reader.Services.Abstractions;

public interface IChatStore
{
    Task<IReadOnlyList<ChatSummaryResponse>> ListAsync(Guid ownerId, CancellationToken token);
    Task<Chat?> FindOwnedAsync(Guid ownerId, Guid chatId, CancellationToken token);
    Task<IReadOnlyList<ChatMessage>?> GetMessagesAsync(Guid ownerId, Guid chatId, long? beforeId, int limit, CancellationToken token);
    Task<bool> HasUserMessagesAsync(Guid chatId, CancellationToken token);
    Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid chatId, long excludedMessageId, int limit, CancellationToken token);
    void Add(Chat chat);
    void AddMessages(params ChatMessage[] messages);
    void Remove(Chat chat);
    Task SaveAsync(CancellationToken token);
}
