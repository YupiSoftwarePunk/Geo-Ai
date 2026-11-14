using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfMessageRequestStore(ChatDbContext database) : IMessageRequestStore
{
    private NpgsqlConnection? activeConnection;
    private Guid activeChat;
    private Guid activeKey;
    internal int? LeaseBackendProcessId => activeConnection?.ProcessID;

    public async Task<IAsyncDisposable?> TryAcquireAsync(Guid chatId, Guid key, CancellationToken token)
    {
        // Session advisory locks survive transaction boundaries and are released by
        // PostgreSQL on process/connection loss. The reservation remains consumed
        // after lock loss, so a retry never starts inference for the same key.
        var input = new byte[32];
        chatId.TryWriteBytes(input.AsSpan(0, 16));
        key.TryWriteBytes(input.AsSpan(16, 16));
        var lockId = BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(input));
        // Use an unpooled session: disposing it must physically release the lock,
        // even when the application's pool disables reset-on-close.
        var settings = new NpgsqlConnectionStringBuilder(database.Database.GetConnectionString()) { Pooling = false };
        var connection = new NpgsqlConnection(settings.ConnectionString);
        try
        {
            await connection.OpenAsync(token);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@id)", connection);
            command.Parameters.AddWithValue("id", lockId);
            if ((bool)(await command.ExecuteScalarAsync(token))!)
            {
                if (activeConnection is not null) throw new InvalidOperationException("A request lease is already active.");
                activeChat = chatId;
                activeKey = key;
                activeConnection = connection;
                return new RequestLease(this, connection);
            }
            await connection.DisposeAsync();
            return null;
        }
        catch { await connection.DisposeAsync(); throw; }
    }

    private sealed class RequestLease(EfMessageRequestStore owner, NpgsqlConnection connection) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            if (ReferenceEquals(owner.activeConnection, connection)) owner.activeConnection = null;
            return connection.DisposeAsync();
        }
    }

    private NpgsqlConnection RequireLease(Guid chatId, Guid key) =>
        activeConnection is { State: System.Data.ConnectionState.Open } connection && activeChat == chatId && activeKey == key
            ? connection : throw new InvalidOperationException("The message request lease is unavailable.");

    public async Task ValidateLeaseAsync(Guid chatId, Guid key, CancellationToken token)
    {
        await using var command = new NpgsqlCommand("SELECT 1", RequireLease(chatId, key));
        await command.ExecuteScalarAsync(token);
    }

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

    public async Task<bool> CompleteAsync(Guid ownerId, Guid chatId, Guid key, long? messageId, MessageRequestFailure? failure, CancellationToken token)
    {
        if (failure is not null)
        {
            if (messageId is not null) throw new ArgumentException("A failed request cannot reference a completed message.");
            return await FinishFailureAsync(ownerId, chatId, key, failure.Value, token);
        }
        await using var command = new NpgsqlCommand("""
            UPDATE chat_message_requests AS request
            SET "Status" = @status, "AssistantMessageId" = @message, "Failure" = @failure
            WHERE request."ChatId" = @chat AND request."Key" = @key AND request."Status" = 'Pending'
              AND EXISTS (SELECT 1 FROM chats WHERE "Id" = @chat AND "UserId" = @owner)
              AND (@failure IS NOT NULL OR (@message IS NOT NULL AND request."AssistantMessageId" = @message
                AND EXISTS (SELECT 1 FROM chat_messages WHERE "Id" = @message AND "ChatId" = @chat
                            AND "Role" = 'Assistant' AND "Status" = 'Completed')))
            """, RequireLease(chatId, key));
        command.Parameters.AddWithValue("chat", chatId);
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("owner", ownerId);
        command.Parameters.AddWithValue("status", failure is null ? "Completed" : "Failed");
        command.Parameters.Add("message", NpgsqlDbType.Bigint).Value = (object?)messageId ?? DBNull.Value;
        command.Parameters.Add("failure", NpgsqlDbType.Text).Value = (object?)failure?.ToString() ?? DBNull.Value;
        return await command.ExecuteNonQueryAsync(token) == 1;
    }

    public Task<ChatMessageRequest?> FindAsync(Guid ownerId, Guid chatId, Guid key, CancellationToken token) =>
        Owned(ownerId, chatId, key).AsNoTracking().SingleOrDefaultAsync(token);

    public Task<bool> InterruptAsync(Guid ownerId, Guid chatId, Guid key, CancellationToken token) =>
        FinishFailureAsync(ownerId, chatId, key, MessageRequestFailure.Interrupted, token);

    private async Task<bool> FinishFailureAsync(Guid ownerId, Guid chatId, Guid key, MessageRequestFailure failure, CancellationToken token)
    {
        // Lock the reservation and update both records in one statement. A completed
        // response must win over interruption if finalization committed first.
        await using var command = new NpgsqlCommand("""
            WITH candidate AS MATERIALIZED (
                SELECT request."ChatId", request."Key", request."AssistantMessageId"
                FROM chat_message_requests AS request
                WHERE request."ChatId" = @chat AND request."Key" = @key AND request."Status" = 'Pending'
                  AND EXISTS (SELECT 1 FROM chats WHERE "Id" = @chat AND "UserId" = @owner)
                FOR UPDATE OF request
            ), updated AS (
                UPDATE chat_message_requests AS request
                SET "Status" = 'Failed', "AssistantMessageId" = NULL, "Failure" = @failure
                FROM candidate
                WHERE request."ChatId" = candidate."ChatId" AND request."Key" = candidate."Key"
                  AND request."Status" = 'Pending'
                  AND NOT EXISTS (SELECT 1 FROM chat_messages AS message
                      WHERE message."Id" = candidate."AssistantMessageId" AND message."ChatId" = @chat
                        AND message."Role" = 'Assistant' AND message."Status" = 'Completed')
                RETURNING candidate."AssistantMessageId" AS message_id
            ), failed_message AS (
                UPDATE chat_messages AS message
                SET "Status" = 'Failed', "Content" = '', "Sources" = ARRAY[]::text[],
                    "SourceFragments" = '[]'::jsonb, "DocumentsSearched" = 0,
                    "Error" = 'Не удалось получить ответ. Повторите запрос с новым ключом.'
                FROM updated WHERE message."Id" = updated.message_id AND message."ChatId" = @chat
                  AND message."Role" = 'Assistant' AND message."Status" = 'Pending'
                RETURNING message."Id"
            )
            SELECT COUNT(*) FROM updated
            """, RequireLease(chatId, key));
        command.Parameters.AddWithValue("chat", chatId);
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("owner", ownerId);
        command.Parameters.AddWithValue("failure", failure.ToString());
        return (long)(await command.ExecuteScalarAsync(token))! == 1;
    }

    public async Task<bool> BindAsync(Guid ownerId, Guid chatId, Guid key, long messageId, CancellationToken token)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE chat_message_requests AS request SET "AssistantMessageId" = @message
            WHERE request."ChatId" = @chat AND request."Key" = @key AND request."Status" = 'Pending'
              AND request."AssistantMessageId" IS NULL
              AND EXISTS (SELECT 1 FROM chats WHERE "Id" = @chat AND "UserId" = @owner)
              AND EXISTS (SELECT 1 FROM chat_messages WHERE "Id" = @message AND "ChatId" = @chat
                          AND "Role" = 'Assistant' AND "Status" = 'Pending')
            """, RequireLease(chatId, key));
        command.Parameters.AddWithValue("chat", chatId);
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("owner", ownerId);
        command.Parameters.AddWithValue("message", messageId);
        return await command.ExecuteNonQueryAsync(token) == 1;
    }

    public async Task SaveInitialAsync(Guid ownerId, Guid chatId, Guid key, ChatMessage assistant,
        Func<CancellationToken, Task> saveChanges, CancellationToken token)
    {
        if (assistant.ChatId != chatId || assistant.Role != ChatMessageRole.Assistant || assistant.Status != ChatMessageStatus.Pending)
            throw new ArgumentException("Invalid pending assistant message.", nameof(assistant));
        await ValidateLeaseAsync(chatId, key, token);
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT 1 FROM chat_message_requests AS request
            WHERE request."ChatId" = {chatId} AND request."Key" = {key}
            FOR UPDATE OF request
            """, token);
        var request = await Owned(ownerId, chatId, key).AsNoTracking().SingleOrDefaultAsync(token);
        if (request is null || request.Status != MessageRequestStatus.Pending || request.AssistantMessageId is not null)
            throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
        await saveChanges(token);
        if (assistant.Id <= 0 || !await database.ChatMessages.AnyAsync(message => message.Id == assistant.Id && message.ChatId == chatId &&
            message.Role == ChatMessageRole.Assistant && message.Status == ChatMessageStatus.Pending, token))
            throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
        var updated = await Owned(ownerId, chatId, key).Where(row => row.Status == MessageRequestStatus.Pending && row.AssistantMessageId == null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.AssistantMessageId, assistant.Id), token);
        if (updated != 1) throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
        await transaction.CommitAsync(token);
    }

    public async Task SaveCompletedAsync(Guid ownerId, Guid chatId, Guid key, long messageId,
        Func<CancellationToken, Task> saveChanges, CancellationToken token)
    {
        // The row lock serializes finalization with recovery even if the advisory
        // session disappears between the health check and transaction commit.
        await ValidateLeaseAsync(chatId, key, token);
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT 1 FROM chat_message_requests AS request
            WHERE request."ChatId" = {chatId} AND request."Key" = {key}
            FOR UPDATE OF request
            """, token);
        var request = await Owned(ownerId, chatId, key).AsNoTracking().SingleOrDefaultAsync(token);
        if (request is null || request.Status != MessageRequestStatus.Pending || request.AssistantMessageId != messageId)
            throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
        await saveChanges(token);
        if (!await database.ChatMessages.AnyAsync(message => message.Id == messageId && message.ChatId == chatId &&
            message.Role == ChatMessageRole.Assistant && message.Status == ChatMessageStatus.Completed, token))
            throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
        var updated = await Owned(ownerId, chatId, key).Where(row => row.Status == MessageRequestStatus.Pending && row.AssistantMessageId == messageId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, MessageRequestStatus.Completed), token);
        if (updated != 1) throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
        await transaction.CommitAsync(token);
    }

    public Task<ChatMessage?> FindMessageAsync(Guid ownerId, Guid chatId, long messageId, CancellationToken token) =>
        database.ChatMessages.AsNoTracking().Include(message => message.DocumentReferences).SingleOrDefaultAsync(message =>
            message.Id == messageId && message.ChatId == chatId && message.Chat.UserId == ownerId, token);

    private IQueryable<ChatMessageRequest> Owned(Guid ownerId, Guid chatId, Guid key) => database.Set<ChatMessageRequest>().Where(request =>
        request.ChatId == chatId && request.Key == key && database.Chats.Any(chat => chat.Id == request.ChatId && chat.UserId == ownerId));
}
