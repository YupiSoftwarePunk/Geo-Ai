namespace doc_reader.Application.Models;

public sealed record ChatAnswer(string Answer, bool UsedDocuments, int DocumentsSearched, IReadOnlyList<string> Sources);
