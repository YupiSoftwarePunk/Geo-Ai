namespace doc_reader.Application.Models;

public sealed record ChatAnswer(string Answer, bool UsedDocuments, int DocumentsSearched, IReadOnlyList<string> Sources)
{
    public IReadOnlyList<doc_reader.Domain.Entities.DocumentFragmentReference> Fragments { get; init; } = [];
}
