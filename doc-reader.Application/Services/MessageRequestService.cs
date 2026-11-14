using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Services;

public sealed class MessageRequestService(IMessageRequestStore requests, IChatStore chats, IAgentChatStore agentChats,
    ICurrentUser actor, IGenerationAccessValidator access, IDocumentLibrary documents, IAgentDocumentLibrary agentDocuments)
{
    public async Task<ChatMessageResponse?> SubmitAsync(Guid chatId, Guid key, string prompt, bool useDocuments, int? contextTokens, bool agent,
        Func<CancellationToken, Task<ChatMessageResponse?>> generate, CancellationToken token)
    {
        if (key == Guid.Empty) throw new ArgumentException("Invalid idempotency key.");
        if (await AccessibleAsync(chatId, agent, token) is null) return null;
        var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { prompt, useDocuments, contextTokens, agent })));
        await using var lease = await requests.TryAcquireAsync(chatId, key, token);
        if (lease is null)
        {
            var existing = await requests.FindAsync(actor.UserId, chatId, key, token);
            if (existing is not null && existing.BodyHash != hash) throw new MessageRequestException(MessageRequestFailure.Conflict);
            throw new MessageRequestException(MessageRequestFailure.InProgress);
        }
        var reservation = await requests.BeginAsync(actor.UserId, chatId, key, hash, agent, token);
        if (reservation is null) return null;
        var saved = reservation.Request;
        if (saved.BodyHash != hash) throw new MessageRequestException(MessageRequestFailure.Conflict);
        if (!reservation.IsNew)
        {
            if (saved.Status == MessageRequestStatus.Pending)
            {
                if (saved.AssistantMessageId is not long pendingId ||
                    await requests.FindMessageAsync(actor.UserId, chatId, pendingId, token) is not { Role: ChatMessageRole.Assistant, Status: ChatMessageStatus.Completed })
                {
                    if (!await requests.InterruptAsync(actor.UserId, chatId, key, token))
                    {
                        var current = await requests.FindAsync(actor.UserId, chatId, key, token);
                        if (current is null) return null;
                        if (current.Status == MessageRequestStatus.Completed && current.AssistantMessageId is long completedId)
                            return await ReadResultAsync(chatId, completedId, agent, token);
                        if (current.Status == MessageRequestStatus.Pending && current.AssistantMessageId is long recoveredId &&
                            await requests.FindMessageAsync(actor.UserId, chatId, recoveredId, token) is { Role: ChatMessageRole.Assistant, Status: ChatMessageStatus.Completed })
                        {
                            if (!await requests.CompleteAsync(actor.UserId, chatId, key, recoveredId, null, token))
                                throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
                            return await ReadResultAsync(chatId, recoveredId, agent, token);
                        }
                        if (current.Status != MessageRequestStatus.Failed || current.Failure != MessageRequestFailure.Interrupted)
                            throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
                    }
                    throw new MessageRequestException(MessageRequestFailure.Interrupted);
                }
                if (!await requests.CompleteAsync(actor.UserId, chatId, key, pendingId, null, token))
                {
                    var current = await requests.FindAsync(actor.UserId, chatId, key, token);
                    if (current is null) return null;
                    if (current.Status != MessageRequestStatus.Completed || current.AssistantMessageId != pendingId)
                        throw new MessageRequestException(MessageRequestFailure.InProgress);
                }
                return await ReadResultAsync(chatId, pendingId, agent, token);
            }
            if (await AccessibleAsync(chatId, agent, token) is null) return null;
            if (saved.Status == MessageRequestStatus.Failed)
                throw new MessageRequestException(saved.Failure ?? MessageRequestFailure.GenerationFailed);
            if (saved.AssistantMessageId is not long id) throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
            return await ReadResultAsync(chatId, id, agent, token);
        }
        var generatedResult = false;
        try
        {
            var result = await generate(token);
            if (result is null)
            {
                await requests.CompleteAsync(actor.UserId, chatId, key, null, agent ? MessageRequestFailure.NotFound : MessageRequestFailure.ChatNotFound, token);
                return null;
            }
            // Once generation has returned, its answer may already be durable. A failure
            // recording the reservation must not turn it into a generation failure.
            generatedResult = true;
            try
            {
                if (!await requests.CompleteAsync(actor.UserId, chatId, key, result.Id, null, token))
                {
                    var current = await requests.FindAsync(actor.UserId, chatId, key, token);
                    if (current is null) return null;
                    if (current.Status != MessageRequestStatus.Completed || current.AssistantMessageId != result.Id)
                        throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
                }
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // The first write might have committed even though its acknowledgement
                // was lost. Re-read before retrying; never run inference a second time.
                var current = await requests.FindAsync(actor.UserId, chatId, key, token);
                if (current is null) return null;
                if (current.BodyHash != hash)
                    throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
                if (current.Status == MessageRequestStatus.Pending)
                {
                    if (!await requests.CompleteAsync(actor.UserId, chatId, key, result.Id, null, token))
                        throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
                }
                else if (current.Status != MessageRequestStatus.Completed || current.AssistantMessageId != result.Id)
                    throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
            }
            return await ReadResultAsync(chatId, result.Id, agent, token);
        }
        catch (Exception exception)
        {
            // Store only a bounded classification, never exception text, prompt or response bodies.
            // On database failure the reservation stays Pending and cannot invoke the model again.
            if (!generatedResult)
            {
                try { await requests.CompleteAsync(actor.UserId, chatId, key, null, Classify(exception), CancellationToken.None); }
                catch (Exception) { }
            }
            throw;
        }
    }

    public async Task BindAsync(Guid chatId, Guid key, long messageId, CancellationToken token)
    {
        if (!await requests.BindAsync(actor.UserId, chatId, key, messageId, token))
            throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
    }

    public Task SaveInitialAsync(Guid chatId, Guid key, ChatMessage assistant,
        Func<CancellationToken, Task> saveChanges, CancellationToken token) =>
        requests.SaveInitialAsync(actor.UserId, chatId, key, assistant, saveChanges, token);

    public Task ValidateLeaseAsync(Guid chatId, Guid key, CancellationToken token) =>
        requests.ValidateLeaseAsync(chatId, key, token);

    public Task SaveCompletedAsync(Guid chatId, Guid key, long messageId,
        Func<CancellationToken, Task> saveChanges, CancellationToken token) =>
        requests.SaveCompletedAsync(actor.UserId, chatId, key, messageId, saveChanges, token);

    private async Task<ChatMessageResponse?> ReadResultAsync(Guid chatId, long id, bool agent, CancellationToken token)
    {
        var chat = await AccessibleAsync(chatId, agent, token);
        if (chat is null) return null;
        var message = await requests.FindMessageAsync(actor.UserId, chatId, id, token);
        if (message is null || message.Role != ChatMessageRole.Assistant || message.Status != ChatMessageStatus.Completed)
            throw new MessageRequestException(MessageRequestFailure.ResultUnavailable);
        await ValidateSourcesAsync(chat, message, agent, token);
        var links = await documents.GetDocumentLinksAsync([message], token);
        if (await AccessibleAsync(chatId, agent, token) is null) return null;
        await ValidateSourcesAsync(chat, message, agent, token);
        return ChatService.ToResponse(message, links[message.Id]);
    }

    private async Task<Chat?> AccessibleAsync(Guid chatId, bool agent, CancellationToken token)
    {
        await access.ValidateAsync(actor.UserId, actor.SessionId, null, token);
        return agent ? await agentChats.FindAsync(actor.UserId, chatId, token) : await chats.FindOwnedAsync(actor.UserId, chatId, token);
    }
    private Task ValidateSourcesAsync(Chat chat, ChatMessage message, bool agent, CancellationToken token) => agent
        ? agentDocuments.ValidateHistoryAsync(chat.AgentVersionId!.Value, [message], token)
        : documents.EnsureHistoryReadableAsync([message], token);

    private static MessageRequestFailure Classify(Exception error) => error switch
    {
        ResourceAccessDeniedException => MessageRequestFailure.AccessDenied,
        NoReadableDocumentsException => MessageRequestFailure.NoReadableDocuments,
        ContextLimitExceededException => MessageRequestFailure.ContextLimitExceeded,
        InferenceOverloadedException => MessageRequestFailure.Overloaded,
        InferenceTimeoutException { Stage: InferenceTimeoutStage.Queue } => MessageRequestFailure.QueueTimeout,
        InferenceTimeoutException { Stage: InferenceTimeoutStage.Request } => MessageRequestFailure.DeadlineExceeded,
        InferenceTimeoutException => MessageRequestFailure.RuntimeTimeout,
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => MessageRequestFailure.Overloaded,
        HttpRequestException => MessageRequestFailure.Unavailable,
        OperationCanceledException => MessageRequestFailure.Interrupted,
        _ => MessageRequestFailure.GenerationFailed
    };
}
