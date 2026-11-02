using System.Text.Json.Serialization;
using System.ComponentModel.DataAnnotations;
using doc_reader.Application.DTO.Documents;

namespace doc_reader.Application.DTO.Chats;

public sealed record CreateChatRequest([StringLength(200)] string? Title = null);

public sealed record RenameChatRequest([Required, StringLength(200)] string Title);

// Model settings belong to the pinned server configuration, not to a send request.
public sealed record SendAgentMessageRequest([Required] string? Prompt, bool UseDocuments = true);

public sealed record SendChatMessageRequest(
    [Required] string? Prompt,
    bool UseDocuments = true,
    [Range(1024, 4096, ErrorMessage = "Размер контекста должен быть от 1024 до 4096 токенов.")]
    int? ContextTokens = null);

public sealed record ChatSummaryResponse(
    Guid Id,
    string Title,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    int MessageCount);

public sealed record ChatDetailResponse(
    Guid Id,
    string Title,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record ChatMessageResponse(
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)] long Id,
    string Role,
    string Content,
    DateTime CreatedAtUtc,
    bool UsedDocuments,
    int DocumentsSearched,
    IReadOnlyList<string> Sources,
    string Status,
    string? Error)
{
    public IReadOnlyList<DocumentLinkResponse> DocumentLinks { get; init; } = [];
}
