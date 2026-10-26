namespace doc_reader.Application.DTO.Chats;

// Separate from the existing CreateChatRequest until agent selection is implemented.
public sealed record CreateAgentChatRequest(Guid AgentId, string? Title = null);

public sealed record AgentChatResponse(
    Guid Id,
    Guid AgentId,
    string Title,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record RenameChatRequest(string Title);

