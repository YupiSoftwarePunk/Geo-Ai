using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfMessageRequestStore(ChatDbContext database) : IMessageRequestStore
{
    public async Task<MessageRequestReservation?> BeginAsync(Guid ownerId, Guid chatId, Guid key, string bodyHash, bool agent, CancellationToken token)
    {
        int inserted;
        try
        {
            inserted = await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO chat_message_requests ("ChatId", "Key", "BodyHash", "Status", "CreatedAtUtc")
                SELECT chat."Id", {key}, {bodyHash}, 'Pending', {DateTime.UtcNow}
                FROM chats chat WHERE chat."Id" = {chatId} AND chat."UserId" = {ownerId}
                    AND ((chat."AgentId" IS NOT NULL) = {agent})
                ON CONFLICT ("ChatId", "Key") DO NOTHING
                """, token);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        { return null; } // A concurrent chat deletion must not resurrect the request.
        var request = await Owned(ownerId, chatId, key).AsNoTracking().SingleOrDefaultAsync(token);
        return request is null ? null : new(request, inserted == 1);
    }

    public async Task<bool> CompleteAsync(Guid ownerId, Guid chatId, Guid key, long? messageId, MessageRequestFailure? failure, CancellationToken token) =>
        await Owned(ownerId, chatId, key).Where(request => request.Status == MessageRequestStatus.Pending).ExecuteUpdateAsync(update => update
            .SetProperty(request => request.Status, failure == null ? MessageRequestStatus.Completed : MessageRequestStatus.Failed)
            .SetProperty(request => request.AssistantMessageId, messageId).SetProperty(request => request.Failure, failure), token) != 0;

    public Task<ChatMessageRequest?> FindAsync(Guid ownerId, Guid chatId, Guid key, CancellationToken token) =>
        Owned(ownerId, chatId, key).AsNoTracking().SingleOrDefaultAsync(token);

    public async Task<bool> BindAsync(Guid ownerId, Guid chatId, Guid key, long messageId, CancellationToken token) =>
        await Owned(ownerId, chatId, key).Where(request => request.Status == MessageRequestStatus.Pending && request.AssistantMessageId == null &&
            database.ChatMessages.Any(message => message.Id == messageId && message.ChatId == chatId && message.Role == ChatMessageRole.Assistant))
            .ExecuteUpdateAsync(update => update.SetProperty(request => request.AssistantMessageId, messageId), token) == 1;

    public Task<ChatMessage?> FindMessageAsync(Guid ownerId, Guid chatId, long messageId, CancellationToken token) =>
        database.ChatMessages.AsNoTracking().Include(message => message.DocumentReferences).SingleOrDefaultAsync(message =>
            message.Id == messageId && message.ChatId == chatId && message.Chat.UserId == ownerId, token);

    private IQueryable<ChatMessageRequest> Owned(Guid ownerId, Guid chatId, Guid key) => database.Set<ChatMessageRequest>().Where(request =>
        request.ChatId == chatId && request.Key == key && database.Chats.Any(chat => chat.Id == request.ChatId && chat.UserId == ownerId));
}
