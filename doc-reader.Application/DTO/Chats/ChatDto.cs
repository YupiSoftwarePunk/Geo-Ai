using System.ComponentModel.DataAnnotations;

namespace doc_reader.Application.DTO.Chats;

public sealed record CreateChatRequest(string? Title = null);

public sealed record SendChatMessageRequest(
    string? Prompt,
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
    long Id,
    string Role,
    string Content,
    DateTime CreatedAtUtc,
    bool UsedDocuments,
    int DocumentsSearched,
    IReadOnlyList<string> Sources,
    string Status,
    string? Error);
