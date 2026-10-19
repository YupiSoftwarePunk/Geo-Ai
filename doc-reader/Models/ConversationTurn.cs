namespace doc_reader.Models;

internal sealed record ConversationTurn(string Role, string Content);

internal sealed record ChatAnswer(string Answer, bool UsedDocuments, int DocumentsSearched, IReadOnlyList<string> Sources);
