using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfAgentMessageStore(ChatDbContext database) : IAgentMessageStore
{
    public async Task<AgentConversation?> FindExecutableAsync(Guid ownerId, Guid chatId, CancellationToken token)
    {
        var chat = await new EfAgentChatStore(database).FindAsync(ownerId, chatId, token);
        if (chat is null) return null;
        var latest = await database.AgentVersions.AsNoTracking().Where(version => version.AgentId == chat.AgentId)
            .OrderByDescending(version => version.Number).Select(version => version.Status).FirstAsync(token);
        if (latest != AgentState.Active) return null;
        var pinned = await database.AgentVersions.AsNoTracking().Include(version => version.KnowledgeSources)
            .SingleOrDefaultAsync(version => version.Id == chat.AgentVersionId && version.AgentId == chat.AgentId && version.Status == AgentState.Active, token);
        if (pinned is null) return null;
        pinned.RequiresDocumentGrounding = await database.Set<AgentGroundingPolicy>().AsNoTracking()
            .AnyAsync(policy => policy.AgentId == pinned.AgentId, token);
        var tracked = await database.Chats.SingleOrDefaultAsync(row => row.Id == chatId && row.UserId == ownerId && row.AgentVersionId == pinned.Id, token);
        return tracked is null ? null : new(tracked, pinned);
    }
    public async Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid ownerId, Guid chatId, long excludedId, int limit, CancellationToken token)
    {
        if (await FindExecutableAsync(ownerId, chatId, token) is null) throw new ResourceAccessDeniedException();
        if (await database.ChatMessages.AnyAsync(message => message.ChatId == chatId && !message.DocumentAccessTracked && (message.UsedDocuments || message.Sources.Length > 0), token)) return [];
        var rows = await database.ChatMessages.AsNoTracking().Include(message => message.DocumentReferences)
            .Where(message => message.ChatId == chatId && message.Chat.UserId == ownerId && message.Chat.AgentId != null && message.Id != excludedId && message.Status == ChatMessageStatus.Completed)
            .OrderByDescending(message => message.Id).Take(limit).ToArrayAsync(token);
        Array.Reverse(rows);
        return rows;
    }
    public void AddMessages(params ChatMessage[] messages) => database.ChatMessages.AddRange(messages);
    public async Task SaveAsync(CancellationToken token) => await database.SaveChangesAsync(token);
}
