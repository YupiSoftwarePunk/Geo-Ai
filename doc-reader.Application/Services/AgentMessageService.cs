using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace doc_reader.Application.Services;

public sealed class AgentMessageService(IAgentMessageStore store, IAgentAnswerGenerator generator, IAgentDocumentLibrary documents,
    IDocumentLibrary links, IGenerationAccessValidator access, ICurrentUser currentUser, ChatHistoryOptions historyOptions, ILogger<AgentMessageService> logger, IInferenceExecutor executor,
    MessageRequestService? requests = null, IToolAccessValidator? toolAccess = null, IAgentDocumentStore? agentDocuments = null,
    IChatOperationLock? chatLock = null, PromptInputLimits? inputLimits = null)
{
    private IChatOperationLock Locks => chatLock ?? ChatMessageLock.Shared;

    public Task<ChatMessageResponse?> SendAsync(Guid chatId, string prompt, bool useDocuments, CancellationToken token, Guid? idempotencyKey = null)
    {
        (inputLimits ?? throw new FeatureNotConfiguredException()).Validate(prompt);
        Task<ChatMessageResponse?> Generate(CancellationToken cancellation) => ExecuteWithChatLockAsync(chatId,
            inner => SendCoreAsync(chatId, prompt, useDocuments, inner, idempotencyKey: idempotencyKey), cancellation);
        return idempotencyKey is Guid key
            ? (requests ?? throw new InvalidOperationException("Message request storage is not configured.")).SubmitAsync(chatId, key, prompt, useDocuments, null, true, Generate, token)
            : Generate(token);
    }

    public Task<ChatMessageResponse?> SendSamplingResultAsync(Guid chatId, string prompt, System.Text.Json.JsonElement result, CancellationToken token)
    {
        (inputLimits ?? throw new FeatureNotConfiguredException()).Validate(prompt);
        var criteria = result.GetProperty("criteria");
        var key = result.TryGetProperty("extractionKey", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;
        var sampling = new StoredSamplingContext(criteria.GetProperty("documentId").GetGuid(),
            criteria.GetProperty("contentHash").GetString() ?? throw new InvalidOperationException("Invalid sampling result."), key, result.Clone());
        return ExecuteWithChatLockAsync(chatId, inner => SendCoreAsync(chatId, prompt, true, inner, sampling), token);
    }

    private Task<ChatMessageResponse?> ExecuteWithChatLockAsync(Guid chatId,
        Func<CancellationToken, Task<ChatMessageResponse?>> operation, CancellationToken token) =>
        executor.ExecuteAfterAsync(chatId, cancellation => Locks.AcquireAsync(chatId, cancellation), operation, token);

    private async Task<ChatMessageResponse?> SendCoreAsync(Guid chatId, string prompt, bool useDocuments, CancellationToken token, StoredSamplingContext? confirmedSampling = null, Guid? idempotencyKey = null)
    {
        await Locks.ValidateAsync(chatId, token);
        var conversation = await store.FindExecutableAsync(currentUser.UserId, chatId, token);
        if (conversation is null) return null;
        var version = conversation.Version;
        (inputLimits ?? throw new FeatureNotConfiguredException()).Validate(prompt, version.ContextTokens, version.MaxOutputTokens);
        useDocuments |= version.RequiresDocumentGrounding;
        await access.ValidateAgentAsync(currentUser.UserId, currentUser.SessionId, chatId, version.Id, token);
        var sampling = confirmedSampling;
        if (sampling is not null)
        {
            await (toolAccess ?? throw new InvalidOperationException("Tool access validation is not configured."))
                .ValidateAsync(currentUser.UserId, currentUser.SessionId, chatId, "sampling_analysis", token);
            useDocuments = true;
        }
        var history = await ConversationHistory.ReadablePairsAsync(
            await store.GetHistoryAsync(currentUser.UserId, chatId, 0, historyOptions.MaxMessages, token),
            (messages, cancellation) => documents.FilterHistoryAsync(version.Id, messages, cancellation), token);
        var user = new ChatMessage { ChatId = chatId, Role = ChatMessageRole.User, Content = prompt, CreatedAtUtc = DateTime.UtcNow, UsedDocuments = useDocuments, Status = ChatMessageStatus.Completed, DocumentAccessTracked = true };
        var assistant = new ChatMessage { ChatId = chatId, Role = ChatMessageRole.Assistant, CreatedAtUtc = DateTime.UtcNow, UsedDocuments = useDocuments, Status = ChatMessageStatus.Pending, DocumentAccessTracked = true };
        store.AddMessages(user, assistant);
        conversation.Chat.UpdatedAtUtc = DateTime.UtcNow;
        var initialSaved = false;
        var guardedFinalization = false;
        try
        {
            await Locks.ValidateAsync(chatId, token);
            if (idempotencyKey is Guid key)
                await (requests ?? throw new InvalidOperationException("Message request storage is not configured."))
                    .SaveInitialAsync(chatId, key, assistant, store.SaveAsync, token);
            else await store.SaveAsync(token);
            initialSaved = true;
            IReadOnlyList<SourceDocument> corpus;
            try
            {
                if (sampling is not null)
                {
                    var rows = await (agentDocuments ?? throw new InvalidOperationException("Agent document storage is not configured."))
                        .ReadableAsync(currentUser.UserId, version.Id, token);
                    var row = rows.SingleOrDefault(item => item.Id == sampling.DocumentId &&
                        string.Equals(item.ContentHash, sampling.ContentHash, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(item.ExtractionKey, sampling.ExtractionKey, StringComparison.Ordinal));
                    corpus = row is null ? [] : [new SourceDocument(row.RelativePath, "", row.Id, row.ContentHash, row.AccessVersion,
                        currentUser.UserId, ExtractionKey: row.ExtractionKey, RequireExtractionKey: true)];
                }
                else corpus = useDocuments ? await documents.LoadAsync(version.Id, token) : Array.Empty<SourceDocument>();
            }
            catch (ResourceAccessDeniedException) when (version.RequiresDocumentGrounding)
            {
                // A grounded agent must not fall back to model memory when no sources remain.
                // Recheck the session/agent before returning an insufficiency response.
                await access.ValidateAgentAsync(currentUser.UserId, currentUser.SessionId, chatId, version.Id, token);
                corpus = [];
            }
            if (useDocuments && corpus.Count == 0 && !version.RequiresDocumentGrounding) throw new NoReadableDocumentsException("No readable agent documents.");
            if (sampling is not null && !corpus.Any(document => document.DocumentId == sampling.DocumentId &&
                    string.Equals(document.ContentHash, sampling.ContentHash, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(document.ExtractionKey, sampling.ExtractionKey, StringComparison.Ordinal)))
            {
                throw new ResourceAccessDeniedException();
            }
            async Task Validate(CancellationToken cancellation)
            {
                await Locks.ValidateAsync(chatId, cancellation);
                if (idempotencyKey is Guid requestKey)
                    await (requests ?? throw new InvalidOperationException("Message request storage is not configured."))
                        .ValidateLeaseAsync(chatId, requestKey, cancellation);
                await access.ValidateAgentAsync(currentUser.UserId, currentUser.SessionId, chatId, version.Id, cancellation);
                await documents.ValidateHistoryAsync(version.Id, history, cancellation);
                if (corpus.Count > 0) await documents.ValidateAsync(version.Id, corpus, cancellation);
                if (sampling is not null) await toolAccess!.ValidateAsync(currentUser.UserId, currentUser.SessionId, chatId, "sampling_analysis", cancellation);
            }
            await Validate(token);
            var inherited = history.SelectMany(message => message.DocumentReferences).Select(reference => reference.DocumentId)
                .Concat(sampling is null ? [] : [sampling.DocumentId]).Distinct().ToArray();
            AddReferences(inherited);
            var answer = version.RequiresDocumentGrounding && corpus.Count == 0
                ? new ChatAnswer("В доступных документах не найдено подтверждающих источников.", false, 0, [])
                : await generator.AnswerForAgentAsync(new(version.Model, version.SystemInstructions, version.ResponseFormat,
                version.ContextTokens, version.Temperature, version.MaxOutputTokens, version.RequiresDocumentGrounding, sampling?.Result), prompt,
                history.Select(message => new ConversationTurn(message.Role == ChatMessageRole.User ? "user" : "assistant", message.Content)).ToArray(),
                useDocuments, corpus, Validate, token);
            await Validate(token);
            if (string.IsNullOrWhiteSpace(answer.Answer)) throw new InvalidOperationException("Empty model answer.");
            if (answer.Sources.Any(source => !corpus.Any(document => document.Source == source))) throw new ResourceAccessDeniedException();
            var responseSources = answer.Sources.Concat(sampling is not null && answer.UsedDocuments
                ? corpus.Where(document => document.DocumentId == sampling.DocumentId).Select(document => document.Source) : []).Distinct(StringComparer.Ordinal).ToArray();
            DocumentLinks.FromSources(responseSources, corpus, answer.Fragments);
            AddReferences(corpus.Where(document => responseSources.Contains(document.Source)).Select(document => document.DocumentId!.Value).Except(inherited).Distinct());
            assistant.Sources = responseSources;
            assistant.SourceFragments = answer.Fragments.ToArray();
            var documentLinks = await links.GetDocumentLinksAsync([assistant], token);
            assistant.Content = answer.Answer;
            assistant.UsedDocuments = answer.UsedDocuments;
            assistant.DocumentsSearched = answer.DocumentsSearched;
            assistant.Status = ChatMessageStatus.Completed;
            assistant.CreatedAtUtc = DateTime.UtcNow;
            conversation.Chat.UpdatedAtUtc = assistant.CreatedAtUtc;
            if (idempotencyKey is Guid completionKey)
            {
                guardedFinalization = true;
                await (requests ?? throw new InvalidOperationException("Message request storage is not configured."))
                    .SaveCompletedAsync(chatId, completionKey, assistant.Id, store.SaveAsync, token);
            }
            else await store.SaveAsync(token);
            await Validate(token);
            return ChatService.ToResponse(assistant, documentLinks[assistant.Id]);

            void AddReferences(IEnumerable<Guid> ids)
            {
                foreach (var id in ids)
                {
                    user.DocumentReferences.Add(new() { MessageId = user.Id, DocumentId = id });
                    assistant.DocumentReferences.Add(new() { MessageId = assistant.Id, DocumentId = id });
                }
            }
        }
        catch
        {
            if (!initialSaved || guardedFinalization || idempotencyKey.HasValue) throw;
            assistant.Content = ""; assistant.Sources = []; assistant.SourceFragments = []; assistant.DocumentsSearched = 0;
            assistant.Status = ChatMessageStatus.Failed; assistant.Error = "Не удалось получить ответ. Повторите запрос позже.";
            assistant.CreatedAtUtc = DateTime.UtcNow; conversation.Chat.UpdatedAtUtc = assistant.CreatedAtUtc;
            try { await Locks.ValidateAsync(chatId, CancellationToken.None); await store.SaveAsync(CancellationToken.None); }
            catch (Exception exception) { logger.LogError("Failed to record agent response state with {ExceptionType} for {ChatId}.", exception.GetType().Name, chatId); }
            throw;
        }
    }
}
