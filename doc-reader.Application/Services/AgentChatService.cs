using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Domain.Entities;
using doc_reader.Application.Exceptions;

namespace doc_reader.Application.Services;

public sealed class AgentChatService(IAgentChatStore store, ICurrentUser currentUser, IDocumentLibrary documents, PaginationOptions pagination, IAgentDocumentLibrary agentDocuments, IGenerationAccessValidator access, IChatOperationLock? chatLock = null, ChatExportLimits? exportLimits = null, IToolAccessValidator? toolAccess = null)
{
    private IChatOperationLock Locks => chatLock ?? ChatMessageLock.Shared;
    public async Task<PageResult<AgentChatResponse>> ListAsync(ListPageRequest page, CancellationToken token)
    {
        var limit = pagination.GetLimit(page.Limit);
        var chats = await store.ListAsync(currentUser.UserId, page.Offset, limit + 1, token);
        return PageResult.FromOffset(chats.Select(ToResponse).ToArray(), limit, page.Offset);
    }

    public async Task<AgentChatResponse?> GetAsync(Guid chatId, CancellationToken token)
    {
        var chat = await store.FindAsync(currentUser.UserId, chatId, token);
        if (chat is null) return null;
        var response = ToResponse(chat);
        if (toolAccess is null) return response;
        try
        {
            await toolAccess.ValidateAsync(currentUser.UserId, currentUser.SessionId, chatId, "sampling_analysis", token);
            return response with { SupportsSamplingAnalysis = true };
        }
        catch (ResourceAccessDeniedException)
        {
            return response;
        }
    }

    public async Task<AgentChatResponse?> RenameAsync(Guid chatId, string title, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 200) throw new ArgumentException("Invalid chat title.");
        title = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        using var lease = await Locks.AcquireAsync(chatId, token);
        await Locks.ValidateAsync(chatId, token);
        if (await store.FindAsync(currentUser.UserId, chatId, token) is null) return null;
        // Validate the live session after waiting, without requiring an executable agent.
        // The store independently checks ownership and current agent assignments.
        await access.ValidateAsync(currentUser.UserId, currentUser.SessionId, null, token);
        await Locks.ValidateAsync(chatId, token);
        var chat = await store.RenameAsync(currentUser.UserId, chatId, title, token);
        return chat is null ? null : ToResponse(chat);
    }

    public async Task<bool> DeleteAsync(Guid chatId, CancellationToken token)
    {
        using var lease = await Locks.AcquireAsync(chatId, token);
        await Locks.ValidateAsync(chatId, token);
        if (await store.FindAsync(currentUser.UserId, chatId, token) is null) return false;
        await access.ValidateAsync(currentUser.UserId, currentUser.SessionId, null, token);
        await Locks.ValidateAsync(chatId, token);
        return await store.DeleteAsync(currentUser.UserId, chatId, token);
    }

    public async Task<PageResult<ChatMessageResponse>?> GetMessagesAsync(Guid chatId, MessagePageRequest page, CancellationToken token)
    {
        var chat = await store.FindAsync(currentUser.UserId, chatId, token);
        if (chat is null) return null;
        var limit = pagination.GetLimit(page.Limit);
        var messages = await store.GetMessagesAsync(currentUser.UserId, chatId, page.GetBeforeId(), limit + 1, token);
        if (messages is null) return null;
        await agentDocuments.ValidateHistoryAsync(chat.AgentVersionId!.Value, messages, token);
        var links = await documents.GetDocumentLinksAsync(messages, token);
        if (await store.FindAsync(currentUser.UserId, chatId, token) is null) return null;
        return PageResult.FromMessages(messages, limit, message => ChatService.ToResponse(message, links[message.Id]));
    }

    public async Task<AgentChatExport?> ExportAsync(Guid chatId, CancellationToken token)
    {
        var chat = await store.FindAsync(currentUser.UserId, chatId, token);
        if (chat is null) return null;
        if (exportLimits?.MaxMessages is not > 0 || exportLimits.MaxUtf8Bytes is not > 0)
            throw new FeatureNotConfiguredException();
        if (exportLimits.MaxMessages == int.MaxValue) throw new FeatureNotConfiguredException();
        var messages = await store.GetExportMessagesAsync(currentUser.UserId, chatId, exportLimits.MaxMessages.Value, exportLimits.MaxUtf8Bytes.Value, token);
        if (messages is null) return null;
        if (messages.Count > exportLimits.MaxMessages.Value) throw new ChatExportTooLargeException();
        await agentDocuments.ValidateHistoryAsync(chat.AgentVersionId!.Value, messages, token);
        var links = await documents.GetDocumentLinksAsync(messages, token);
        if (await store.FindAsync(currentUser.UserId, chatId, token) is null) return null;
        return new(ToResponse(chat), messages.Select(message => ChatService.ToResponse(message, links[message.Id])).ToArray());
    }

    public async Task<AgentChatResponse?> CreateAsync(CreateAgentChatRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.AgentId == Guid.Empty || request.Title?.Length > 200) throw new ArgumentException("Invalid agent chat request.");
        var title = string.Join(' ', (request.Title ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var chat = await store.CreateAsync(currentUser.UserId, request.AgentId, title.Length == 0 ? "New chat" : title, token);
        return chat is null ? null : ToResponse(chat);
    }

    private static AgentChatResponse ToResponse(Chat chat) => new(chat.Id, chat.AgentId!.Value, chat.Title, chat.CreatedAtUtc, chat.UpdatedAtUtc);
}
