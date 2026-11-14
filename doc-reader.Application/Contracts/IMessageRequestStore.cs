using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IMessageRequestStore
{
    Task<MessageRequestReservation?> BeginAsync(Guid ownerId, Guid chatId, Guid key, string bodyHash, bool agent, CancellationToken token);
    Task<ChatMessageRequest?> FindAsync(Guid ownerId, Guid chatId, Guid key, CancellationToken token);
    Task<bool> BindAsync(Guid ownerId, Guid chatId, Guid key, long messageId, CancellationToken token);
    Task<bool> CompleteAsync(Guid ownerId, Guid chatId, Guid key, long? messageId, MessageRequestFailure? failure, CancellationToken token);
    Task<ChatMessage?> FindMessageAsync(Guid ownerId, Guid chatId, long messageId, CancellationToken token);
}
