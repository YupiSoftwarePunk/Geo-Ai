namespace doc_reader.Contracts;

public sealed record CreateChatRequest(string? Title = null);

public sealed record SendChatMessageRequest(string? Prompt, bool UseDocuments = true);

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
