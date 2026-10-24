using System.Collections.Concurrent;
using doc_reader.Contracts;
using doc_reader.Data;
using doc_reader.Data.Entities;
using doc_reader.Models;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace doc_reader.Services;

public sealed class ChatService(
    ChatDbContext database,
    RagPipeline rag,
    IConfiguration configuration,
    ILogger<ChatService> logger,
    IHttpContextAccessor httpContext)
{
    private const int HistoryMessageLimit = 12;
    private Guid CurrentUserId => Guid.Parse(httpContext.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? throw new UnauthorizedAccessException("A signed-in account is required."));
    private IQueryable<Chat> OwnedChats => database.Chats.Where(chat => chat.UserId == CurrentUserId);
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> ChatLocks = new();

    private readonly string _documentRoot = Path.GetFullPath(
        configuration["DOCUMENT_ROOT"] ?? Path.Combine(AppContext.BaseDirectory, "documents"));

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

        database.Chats.Add(chat);
        await database.SaveChangesAsync(cancellationToken);
        return ToSummary(chat, 0);
    }

    public async Task<IReadOnlyList<ChatSummaryResponse>> GetChatsAsync(CancellationToken cancellationToken)
    {
        return await OwnedChats
            .AsNoTracking()
            .OrderByDescending(chat => chat.UpdatedAtUtc)
            .Select(chat => new ChatSummaryResponse(
                chat.Id,
                chat.Title,
                chat.CreatedAtUtc,
                chat.UpdatedAtUtc,
                chat.Messages.Count))
            .ToListAsync(cancellationToken);
    }

    public async Task<ChatDetailResponse?> GetChatAsync(Guid chatId, CancellationToken cancellationToken)
    {
        return await OwnedChats
            .AsNoTracking()
            .Where(chat => chat.Id == chatId)
            .Select(chat => new ChatDetailResponse(chat.Id, chat.Title, chat.CreatedAtUtc, chat.UpdatedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ChatMessageResponse>?> GetMessagesAsync(
        Guid chatId,
        long? beforeMessageId,
        int limit,
        CancellationToken cancellationToken)
    {
        if (!await OwnedChats.AnyAsync(chat => chat.Id == chatId, cancellationToken))
        {
            return null;
        }

        var query = database.ChatMessages.AsNoTracking().Where(message => message.ChatId == chatId);
        if (beforeMessageId.HasValue)
        {
            query = query.Where(message => message.Id < beforeMessageId.Value);
        }

        var messages = await query
            .OrderByDescending(message => message.Id)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(cancellationToken);

        messages.Reverse();
        return messages.Select(ToResponse).ToArray();
    }

    public async Task<ChatMessageResponse?> SendMessageAsync(
        Guid chatId,
        string prompt,
        bool useDocuments,
        int? contextTokens,
        CancellationToken cancellationToken)
    {
        var chatLock = ChatLocks.GetOrAdd(chatId, static _ => new SemaphoreSlim(1, 1));
        await chatLock.WaitAsync(cancellationToken);
        try
        {
            var chat = await OwnedChats.SingleOrDefaultAsync(
                item => item.Id == chatId,
                cancellationToken);
            if (chat is null)
            {
                return null;
            }

            var hadUserMessages = await database.ChatMessages.AnyAsync(
                message => message.ChatId == chatId && message.Role == ChatMessageRole.User,
                cancellationToken);

            var userMessage = new ChatMessage
            {
                ChatId = chatId,
                Role = ChatMessageRole.User,
                Content = prompt,
                CreatedAtUtc = DateTime.UtcNow,
                UsedDocuments = useDocuments,
                Status = ChatMessageStatus.Completed
            };
            var assistantMessage = new ChatMessage
            {
                ChatId = chatId,
                Role = ChatMessageRole.Assistant,
                Content = string.Empty,
                CreatedAtUtc = DateTime.UtcNow,
                UsedDocuments = useDocuments,
                Status = ChatMessageStatus.Pending
            };

            database.ChatMessages.AddRange(userMessage, assistantMessage);
            if (!hadUserMessages && chat.Title == "New chat")
            {
                chat.Title = NormalizeTitle(prompt) ?? chat.Title;
            }

            chat.UpdatedAtUtc = DateTime.UtcNow;
            await database.SaveChangesAsync(cancellationToken);

            try
            {
                var historyEntities = await database.ChatMessages
                    .AsNoTracking()
                    .Where(message => message.ChatId == chatId &&
                                      message.Id != userMessage.Id &&
                                      message.Status == ChatMessageStatus.Completed)
                    .OrderByDescending(message => message.Id)
                    .Take(HistoryMessageLimit)
                    .ToListAsync(cancellationToken);
                historyEntities.Reverse();
                var history = historyEntities
                    .Select(message => new ConversationTurn(
                        message.Role == ChatMessageRole.Assistant ? "assistant" : "user",
                        message.Content))
                    .ToArray();

                IReadOnlyList<SourceDocument> documents = Array.Empty<SourceDocument>();
                if (useDocuments)
                {
                    documents = await DocumentLoader.LoadAllAsync(_documentRoot, cancellationToken);
                    if (documents.Count == 0)
                    {
                        throw new NoReadableDocumentsException(
                            "No readable documents were found in the documents directory.");
                    }
                }

                var result = await rag.AnswerInConversationAsync(
                    prompt,
                    history,
                    useDocuments,
                    documents,
                    contextTokens,
                    cancellationToken);

                assistantMessage.Content = result.Answer;
                assistantMessage.UsedDocuments = result.UsedDocuments;
                assistantMessage.DocumentsSearched = result.DocumentsSearched;
                assistantMessage.Sources = result.Sources.ToArray();
                assistantMessage.Status = ChatMessageStatus.Completed;
                assistantMessage.CreatedAtUtc = DateTime.UtcNow;
                chat.UpdatedAtUtc = assistantMessage.CreatedAtUtc;
                await database.SaveChangesAsync(cancellationToken);

                return ToResponse(assistantMessage);
            }
            catch (Exception)
            {
                assistantMessage.Status = ChatMessageStatus.Failed;
                assistantMessage.Error = "Не удалось получить ответ. Повторите запрос позже.";
                assistantMessage.CreatedAtUtc = DateTime.UtcNow;
                chat.UpdatedAtUtc = assistantMessage.CreatedAtUtc;
                try
                {
                    await database.SaveChangesAsync(CancellationToken.None);
                }
                catch (Exception saveException)
                {
                    logger.LogError(saveException, "Failed to record the failed response for chat {ChatId}.", chatId);
                }

                throw;
            }
        }
        finally
        {
            chatLock.Release();
        }
    }

    public async Task<bool> DeleteAsync(Guid chatId, CancellationToken cancellationToken)
    {
        var chat = await OwnedChats.SingleOrDefaultAsync(item => item.Id == chatId, cancellationToken);
        if (chat is null)
        {
            return false;
        }

        database.Chats.Remove(chat);
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static ChatSummaryResponse ToSummary(Chat chat, int messageCount) =>
        new(chat.Id, chat.Title, chat.CreatedAtUtc, chat.UpdatedAtUtc, messageCount);

    internal static ChatMessageResponse ToResponse(ChatMessage message) =>
        new(
            message.Id,
            message.Role.ToString().ToLowerInvariant(),
            message.Content,
            message.CreatedAtUtc,
            message.UsedDocuments,
            message.DocumentsSearched,
            message.Sources,
            message.Status.ToString().ToLowerInvariant(),
            message.Error);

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

public sealed class NoReadableDocumentsException(string message) : Exception(message);
