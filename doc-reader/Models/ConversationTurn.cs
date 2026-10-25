namespace doc_reader.Models;

public sealed record ConversationTurn(string Role, string Content);

public sealed record ChatAnswer(string Answer, bool UsedDocuments, int DocumentsSearched, IReadOnlyList<string> Sources);
