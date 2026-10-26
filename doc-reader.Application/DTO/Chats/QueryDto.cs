namespace doc_reader.Application.DTO.Chats;

public sealed record QueryRequest(string? Prompt, bool UseDocuments = true);
public sealed record QueryResponse(string Answer, bool UsedDocuments, int DocumentsSearched, IReadOnlyList<string> Sources);
