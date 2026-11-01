using doc_reader.Application.DTO.Chats;

namespace doc_reader.Application.Models;

public sealed record AgentChatExport(AgentChatResponse Chat, IReadOnlyList<ChatMessageResponse> Messages);
