using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;

namespace doc_reader.Application.Services;

public sealed class AgentChatService(IAgentChatStore store, ICurrentUser currentUser)
{
    public async Task<AgentChatResponse?> CreateAsync(CreateAgentChatRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.AgentId == Guid.Empty || request.Title?.Length > 200) throw new ArgumentException("Invalid agent chat request.");
        var title = string.Join(' ', (request.Title ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var chat = await store.CreateAsync(currentUser.UserId, request.AgentId, title.Length == 0 ? "New chat" : title, token);
        return chat is null ? null : new AgentChatResponse(chat.Id, chat.AgentId!.Value, chat.Title, chat.CreatedAtUtc, chat.UpdatedAtUtc);
    }
}
