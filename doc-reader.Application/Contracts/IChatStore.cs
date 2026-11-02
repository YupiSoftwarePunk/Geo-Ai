using doc_reader.Application.DTO.Chats;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IChatStore
{
    Task<IReadOnlyList<ChatSummaryResponse>> ListAsync(Guid ownerId, int offset, int limit, CancellationToken token);
    Task<Chat?> FindOwnedAsync(Guid ownerId, Guid chatId, CancellationToken token);
    Task<Chat?> RenameAsync(Guid ownerId, Guid chatId, string title, CancellationToken token);
    Task<IReadOnlyList<ChatMessage>?> GetMessagesAsync(Guid ownerId, Guid chatId, long? beforeId, int limit, CancellationToken token);
    Task<bool> HasUserMessagesAsync(Guid ownerId, Guid chatId, CancellationToken token);
    Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid ownerId, Guid chatId, long excludedMessageId, int limit, CancellationToken token);
    void Add(Chat chat);
    void AddMessages(params ChatMessage[] messages);
    void Remove(Chat chat);
    Task SaveAsync(CancellationToken token);
}
