using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Chats;
using Microsoft.Extensions.Logging;
using doc_reader.Application.Contracts;
using doc_reader.Domain.Entities;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Application.Exceptions;
using doc_reader.Application.DTO.Documents;

namespace doc_reader.Application.Services;

public sealed class ChatService(
    IChatStore store,
    IAnswerGenerator rag,
    ChatHistoryOptions historyOptions,
    PaginationOptions pagination,
    ILogger<ChatService> logger,
    ICurrentUser currentUser,
    IDocumentLibrary documentLibrary,
    IGenerationAccessValidator access,
    IInferenceExecutor executor,
    MessageRequestService? requests = null, IChatOperationLock? chatLock = null, PromptInputLimits? inputLimits = null)
{
    private Guid CurrentUserId => currentUser.UserId;
    private IChatOperationLock ChatLocks => chatLock ?? ChatMessageLock.Shared;

    public IReadOnlyList<string> SupportedExtensions => documentLibrary.SupportedExtensions;

    public async Task<ChatSummaryResponse> CreateAsync(string? title, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var chat = new Chat
        {
            UserId = CurrentUserId,
            Title = NormalizeTitle(title) ?? "New chat",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        store.Add(chat);
        await store.SaveAsync(cancellationToken);
        return ToSummary(chat, 0);
    }

    public async Task<PageResult<ChatSummaryResponse>> GetChatsAsync(ListPageRequest page, CancellationToken cancellationToken)
    {
        var limit = pagination.GetLimit(page.Limit);
        return PageResult.FromOffset(await store.ListAsync(CurrentUserId, page.Offset, limit + 1, cancellationToken), limit, page.Offset);
    }

    public async Task<ChatDetailResponse?> GetChatAsync(Guid chatId, CancellationToken cancellationToken)
    {
        var chat = await store.FindOwnedAsync(CurrentUserId, chatId, cancellationToken);
        return chat is null ? null : new ChatDetailResponse(chat.Id, chat.Title, chat.CreatedAtUtc, chat.UpdatedAtUtc);
    }

    public async Task<PageResult<ChatMessageResponse>?> GetMessagesAsync(
        Guid chatId, MessagePageRequest page, CancellationToken cancellationToken)
    {
        var limit = pagination.GetLimit(page.Limit);
        var messages = await store.GetMessagesAsync(CurrentUserId, chatId, page.GetBeforeId(), limit + 1, cancellationToken);
        if (messages is null) return null;
        var links = await documentLibrary.GetDocumentLinksAsync(messages, cancellationToken);
        return PageResult.FromMessages(messages, limit, message => ToResponse(message, links[message.Id]));
    }

    public async Task<ChatDetailResponse?> RenameAsync(Guid chatId, string title, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 200) throw new ArgumentException("Invalid chat title.");
        using var lease = await ChatLocks.AcquireAsync(chatId, token);
        await ChatLocks.ValidateAsync(chatId, token);
        if (await store.FindOwnedAsync(CurrentUserId, chatId, token) is null) return null;
        // Session/role may have changed while waiting for an in-flight send.
        await access.ValidateAsync(CurrentUserId, currentUser.SessionId, chatId, token);
        await ChatLocks.ValidateAsync(chatId, token);
        var chat = await store.RenameAsync(CurrentUserId, chatId, NormalizeTitle(title)!, token);
        return chat is null ? null : new ChatDetailResponse(chat.Id, chat.Title, chat.CreatedAtUtc, chat.UpdatedAtUtc);
    }
    public Task<ChatMessageResponse?> SendMessageAsync(Guid chatId, string prompt, bool useDocuments, int? contextTokens,
        CancellationToken cancellationToken, Func<string, CancellationToken, Task>? onDelta = null, Guid? idempotencyKey = null)
    {
        (inputLimits ?? throw new FeatureNotConfiguredException()).Validate(prompt, contextTokens);
        Task<ChatMessageResponse?> Generate(CancellationToken token) => executor.ExecuteAfterAsync(chatId,
            cancellation => ChatLocks.AcquireAsync(chatId, cancellation),
            cancellation => SendMessageCoreAsync(chatId, prompt, useDocuments, contextTokens, cancellation, onDelta, idempotencyKey), token);
        return idempotencyKey is Guid key
            ? (requests ?? throw new InvalidOperationException("Message request storage is not configured.")).SubmitAsync(chatId, key, prompt, useDocuments, contextTokens, false, Generate, cancellationToken)
            : Generate(cancellationToken);
    }

    private async Task<ChatMessageResponse?> SendMessageCoreAsync(
        Guid chatId,
        string prompt,
        bool useDocuments,
        int? contextTokens,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task>? onDelta = null, Guid? idempotencyKey = null)
    {
        {
            await ChatLocks.ValidateAsync(chatId, cancellationToken);
            var chat = await store.FindOwnedAsync(CurrentUserId, chatId, cancellationToken);
            if (chat is null)
            {
                return null;
            }

            await access.ValidateAsync(CurrentUserId, currentUser.SessionId, chatId, cancellationToken);

            var hadUserMessages = await store.HasUserMessagesAsync(CurrentUserId, chatId, cancellationToken);

            var userMessage = new ChatMessage
            {
                ChatId = chatId,
                Role = ChatMessageRole.User,
                Content = prompt,
                CreatedAtUtc = DateTime.UtcNow,
                UsedDocuments = useDocuments,
                Status = ChatMessageStatus.Completed,
                DocumentAccessTracked = true
            };
            var assistantMessage = new ChatMessage
            {
                ChatId = chatId,
                Role = ChatMessageRole.Assistant,
                Content = string.Empty,
                CreatedAtUtc = DateTime.UtcNow,
                UsedDocuments = useDocuments,
                Status = ChatMessageStatus.Pending,
                DocumentAccessTracked = true
            };

            store.AddMessages(userMessage, assistantMessage);
            if (!hadUserMessages && chat.Title == "New chat" && chat.CreatedAtUtc == chat.UpdatedAtUtc)
            {
                chat.Title = NormalizeTitle(prompt) ?? chat.Title;
            }

            chat.UpdatedAtUtc = DateTime.UtcNow;

            var partialAnswer = new System.Text.StringBuilder();
            Func<CancellationToken, Task>? validatePartial = null;
            IReadOnlyList<SourceDocument> documents = Array.Empty<SourceDocument>();
            var initialSaved = false;
            var guardedFinalization = false;
            try
            {
                await ChatLocks.ValidateAsync(chatId, cancellationToken);
                if (idempotencyKey is Guid key)
                    await (requests ?? throw new InvalidOperationException("Message request storage is not configured."))
                        .SaveInitialAsync(chatId, key, assistantMessage, store.SaveAsync, cancellationToken);
                else await store.SaveAsync(cancellationToken);
                initialSaved = true;
                var historyEntities = await ConversationHistory.ReadablePairsAsync(
                    await store.GetHistoryAsync(CurrentUserId, chatId, userMessage.Id, historyOptions.MaxMessages, cancellationToken),
                    documentLibrary.FilterHistoryAsync, cancellationToken);
                var history = historyEntities
                    .Where(message => !string.IsNullOrWhiteSpace(message.Content))
                    .Select(message => new ConversationTurn(
                        message.Role == ChatMessageRole.Assistant ? "assistant" : "user",
                        message.Content))
                    .ToArray();

                if (useDocuments)
                {
                    documents = await documentLibrary.LoadAsync(cancellationToken);
                    if (documents.Count == 0)
                    {
                        throw new NoReadableDocumentsException(
                            "No readable documents were found in the documents directory.");
                    }
                }

                async Task Validate(CancellationToken token)
                {
                    await ChatLocks.ValidateAsync(chatId, token);
                    if (idempotencyKey is Guid requestKey)
                        await (requests ?? throw new InvalidOperationException("Message request storage is not configured."))
                            .ValidateLeaseAsync(chatId, requestKey, token);
                    await access.ValidateAsync(CurrentUserId, currentUser.SessionId, chatId, token);
                    await documentLibrary.EnsureHistoryReadableAsync(historyEntities, token);
                    if (documents.Count > 0) await documentLibrary.ValidateAsync(documents, token);
                }
                validatePartial = Validate;
                await Validate(cancellationToken);
                var references = historyEntities.SelectMany(message => message.DocumentReferences).Select(reference => reference.DocumentId).Distinct().ToArray();
                foreach (var id in references)
                {
                    userMessage.DocumentReferences.Add(new MessageDocumentReference { DocumentId = id, MessageId = userMessage.Id });
                    assistantMessage.DocumentReferences.Add(new MessageDocumentReference { DocumentId = id, MessageId = assistantMessage.Id });
                }

                var result = await rag.AnswerInConversationAsync(
                    prompt,
                    history,
                    useDocuments,
                    documents,
                    contextTokens,
                    cancellationToken,
                    Validate,
                    onDelta is null ? null : async (delta, token) =>
                    {
                        await Validate(token);
                        partialAnswer.Append(delta);
                        await onDelta(delta, token);
                    });

                if (string.IsNullOrWhiteSpace(result.Answer))
                    throw new InvalidOperationException("The model returned an empty answer.");

                await Validate(cancellationToken);
                if (result.Sources.Any(source => !documents.Any(document => document.Source == source))) throw new ResourceAccessDeniedException();
                DocumentLinks.FromSources(result.Sources, documents, result.Fragments); // Reject ambiguous identifiers before persistence.
                foreach (var id in documents.Where(document => document.DocumentId.HasValue && result.Sources.Contains(document.Source))
                    .Select(document => document.DocumentId!.Value).Except(references).Distinct())
                {
                    userMessage.DocumentReferences.Add(new MessageDocumentReference { DocumentId = id, MessageId = userMessage.Id });
                    assistantMessage.DocumentReferences.Add(new MessageDocumentReference { DocumentId = id, MessageId = assistantMessage.Id });
                }

                assistantMessage.Sources = result.Sources.ToArray();
                assistantMessage.SourceFragments = result.Fragments.ToArray();
                var links = await documentLibrary.GetDocumentLinksAsync([assistantMessage], cancellationToken);
                assistantMessage.Content = result.Answer;
                assistantMessage.UsedDocuments = result.UsedDocuments;
                assistantMessage.DocumentsSearched = result.DocumentsSearched;
                assistantMessage.Status = ChatMessageStatus.Completed;
                assistantMessage.CreatedAtUtc = DateTime.UtcNow;
                chat.UpdatedAtUtc = assistantMessage.CreatedAtUtc;
                if (idempotencyKey is Guid completionKey)
                {
                    guardedFinalization = true;
                    await (requests ?? throw new InvalidOperationException("Message request storage is not configured."))
                        .SaveCompletedAsync(chatId, completionKey, assistantMessage.Id, store.SaveAsync, cancellationToken);
                }
                else await store.SaveAsync(cancellationToken);
                await Validate(cancellationToken);

                return ToResponse(assistantMessage, links[assistantMessage.Id]);
            }
            catch (Exception)
            {
                // A commit acknowledgement can be lost; do not overwrite a possibly
                // committed response outside the request's guarded transaction.
                if (!initialSaved || guardedFinalization || idempotencyKey.HasValue) throw;
                // Keep interrupted streams only while the original access remains valid.
                // A failed final check/save must never persist an unvalidated model result.
                var partial = string.Empty;
                if (assistantMessage.Status == ChatMessageStatus.Pending && partialAnswer.Length > 0 && validatePartial is not null)
                {
                    try
                    {
                        await validatePartial(CancellationToken.None);
                        partial = partialAnswer.ToString();
                        // Interrupted streams have no completed source list. Track every
                        // candidate document so their stored prefix cannot bypass later revocation.
                        foreach (var id in documents.Where(document => document.DocumentId.HasValue)
                            .Select(document => document.DocumentId!.Value).Distinct())
                        {
                            if (!userMessage.DocumentReferences.Any(reference => reference.DocumentId == id))
                                userMessage.DocumentReferences.Add(new MessageDocumentReference { DocumentId = id, MessageId = userMessage.Id });
                            if (!assistantMessage.DocumentReferences.Any(reference => reference.DocumentId == id))
                                assistantMessage.DocumentReferences.Add(new MessageDocumentReference { DocumentId = id, MessageId = assistantMessage.Id });
                        }
                    }
                    catch (Exception) { /* Revoked access discards generated content. */ }
                }
                assistantMessage.Content = partial;
                assistantMessage.Sources = [];
                assistantMessage.SourceFragments = [];
                assistantMessage.DocumentsSearched = 0;
                assistantMessage.Status = ChatMessageStatus.Failed;
                assistantMessage.Error = "Не удалось получить ответ. Повторите запрос позже.";
                assistantMessage.CreatedAtUtc = DateTime.UtcNow;
                chat.UpdatedAtUtc = assistantMessage.CreatedAtUtc;
                try
                {
                    await ChatLocks.ValidateAsync(chatId, CancellationToken.None);
                    await store.SaveAsync(CancellationToken.None);
                }
                catch (Exception saveException)
                {
                    logger.LogError("Failed to record the failed response for chat {ChatId}: {ExceptionType}.", chatId, saveException.GetType().Name);
                }

                throw;
            }
        }
    }

    public async Task<bool> DeleteAsync(Guid chatId, CancellationToken cancellationToken)
    {
        using var lease = await ChatLocks.AcquireAsync(chatId, cancellationToken);
        await ChatLocks.ValidateAsync(chatId, cancellationToken);
        var chat = await store.FindOwnedAsync(CurrentUserId, chatId, cancellationToken);
        if (chat is null)
        {
            return false;
        }

        await access.ValidateAsync(CurrentUserId, currentUser.SessionId, chatId, cancellationToken);
        await ChatLocks.ValidateAsync(chatId, cancellationToken);
        store.Remove(chat);
        await store.SaveAsync(cancellationToken);
        return true;
    }

    private static ChatSummaryResponse ToSummary(Chat chat, int messageCount) =>
        new(chat.Id, chat.Title, chat.CreatedAtUtc, chat.UpdatedAtUtc, messageCount);

    internal static ChatMessageResponse ToResponse(ChatMessage message, IReadOnlyList<DocumentLinkResponse>? links = null) =>
        new(
            message.Id,
            message.Role.ToString().ToLowerInvariant(),
            message.Content,
            message.CreatedAtUtc,
            message.UsedDocuments,
            message.DocumentsSearched,
            message.Sources.Select(DocumentLinks.DisplayName).ToArray(),
            message.Status.ToString().ToLowerInvariant(),
            message.Error)
        { DocumentLinks = links ?? [] };

    private static string? NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var normalized = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return Truncate(normalized, 200);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
