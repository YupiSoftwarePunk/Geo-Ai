using doc_reader.Application.DTO.Chats;
using doc_reader.Infrastructure.Persistence;
using doc_reader.Domain.Entities;
using doc_reader.Application.Contracts;
using Microsoft.EntityFrameworkCore;
using doc_reader.Application.Exceptions;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfChatStore(ChatDbContext database) : IChatStore
{
    public async Task<IReadOnlyList<ChatSummaryResponse>> ListAsync(Guid ownerId, int offset, int limit, CancellationToken token) =>
        await database.Chats.AsNoTracking().Where(chat => chat.UserId == ownerId && chat.AgentId == null)
            .OrderByDescending(chat => chat.UpdatedAtUtc).ThenBy(chat => chat.Id).Skip(offset).Take(limit)
            .Select(chat => new ChatSummaryResponse(chat.Id, chat.Title, chat.CreatedAtUtc, chat.UpdatedAtUtc, chat.Messages.Count))
            .ToListAsync(token);

    public Task<Chat?> FindOwnedAsync(Guid ownerId, Guid chatId, CancellationToken token) =>
        database.Chats.SingleOrDefaultAsync(chat => chat.Id == chatId && chat.UserId == ownerId && chat.AgentId == null, token);

    public async Task<Chat?> RenameAsync(Guid ownerId, Guid chatId, string title, CancellationToken token)
    {
        var owned = database.Chats.Where(chat => chat.Id == chatId && chat.UserId == ownerId && chat.AgentId == null);
        var changed = await owned.ExecuteUpdateAsync(update => update.SetProperty(chat => chat.Title, title)
            .SetProperty(chat => chat.UpdatedAtUtc, DateTime.UtcNow), token);
        return changed == 0 ? null : await owned.AsNoTracking().SingleOrDefaultAsync(token);
    }

    public async Task<IReadOnlyList<ChatMessage>?> GetMessagesAsync(Guid ownerId, Guid chatId, long? beforeId, int limit, CancellationToken token)
    {
        if (!await database.Chats.AnyAsync(chat => chat.Id == chatId && chat.UserId == ownerId && chat.AgentId == null, token)) return null;
        if (await LegacyTaintAsync(chatId, token)) throw new ResourceAccessDeniedException();
        var query = database.ChatMessages.AsNoTracking().Include(message => message.DocumentReferences)
            .Where(message => message.ChatId == chatId && message.Chat.UserId == ownerId && message.Chat.AgentId == null);
        if (beforeId.HasValue) query = query.Where(message => message.Id < beforeId.Value);
        var messages = await query.OrderByDescending(message => message.Id).Take(limit).ToListAsync(token);
        messages.Reverse();
        return messages;
    }

    public Task<bool> HasUserMessagesAsync(Guid ownerId, Guid chatId, CancellationToken token) =>
        database.ChatMessages.AnyAsync(message => message.ChatId == chatId && message.Chat.UserId == ownerId &&
            message.Chat.AgentId == null && message.Role == ChatMessageRole.User, token);

    public async Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid ownerId, Guid chatId, long excludedMessageId, int limit, CancellationToken token)
    {
        if (!await database.Chats.AnyAsync(chat => chat.Id == chatId && chat.UserId == ownerId && chat.AgentId == null, token)) throw new ResourceAccessDeniedException();
        if (await LegacyTaintAsync(chatId, token)) return [];
        var messages = await database.ChatMessages.AsNoTracking().Include(message => message.DocumentReferences)
            .Where(message => message.ChatId == chatId && message.Chat.UserId == ownerId && message.Chat.AgentId == null &&
                message.Id != excludedMessageId && message.Status == ChatMessageStatus.Completed)
            .OrderByDescending(message => message.Id).Take(limit).ToListAsync(token);
        messages.Reverse();
        return messages;
    }

    public void Add(Chat chat) => database.Chats.Add(chat);
    private Task<bool> LegacyTaintAsync(Guid chatId, CancellationToken token) => database.ChatMessages.AnyAsync(message =>
        message.ChatId == chatId && !message.DocumentAccessTracked && (message.UsedDocuments || message.Sources.Length > 0), token);
    public void AddMessages(params ChatMessage[] messages) => database.ChatMessages.AddRange(messages);
    public void Remove(Chat chat) => database.Chats.Remove(chat);
    public async Task SaveAsync(CancellationToken token) => await database.SaveChangesAsync(token);
}
