using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IMessageRequestStore
{
    Task<IAsyncDisposable?> TryAcquireAsync(Guid chatId, Guid key, CancellationToken token);
    Task ValidateLeaseAsync(Guid chatId, Guid key, CancellationToken token);
    Task<MessageRequestReservation?> BeginAsync(Guid ownerId, Guid chatId, Guid key, string bodyHash, bool agent, CancellationToken token);
    Task<ChatMessageRequest?> FindAsync(Guid ownerId, Guid chatId, Guid key, CancellationToken token);
    Task<bool> BindAsync(Guid ownerId, Guid chatId, Guid key, long messageId, CancellationToken token);
    Task SaveInitialAsync(Guid ownerId, Guid chatId, Guid key, ChatMessage assistant,
        Func<CancellationToken, Task> saveChanges, CancellationToken token);
    Task SaveCompletedAsync(Guid ownerId, Guid chatId, Guid key, long messageId,
        Func<CancellationToken, Task> saveChanges, CancellationToken token);
    Task<bool> InterruptAsync(Guid ownerId, Guid chatId, Guid key, CancellationToken token);
    Task<bool> CompleteAsync(Guid ownerId, Guid chatId, Guid key, long? messageId, MessageRequestFailure? failure, CancellationToken token);
    Task<ChatMessage?> FindMessageAsync(Guid ownerId, Guid chatId, long messageId, CancellationToken token);
}
