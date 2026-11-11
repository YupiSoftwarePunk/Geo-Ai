using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Infrastructure.Documents;

// Ordinary and agent RAG must load the same authorized version and provenance.
internal static class SourceDocumentReader
{
    internal static async Task<SourceDocument?> ReadAsync(Document row, Guid userId, IDocumentCatalogStore catalog,
        IDocumentContentReader reader, CancellationToken token)
    {
        await catalog.ValidateAsync(userId, [new(row.RelativePath, "", row.Id, row.ContentHash, row.AccessVersion, userId)], token);
        var content = await reader.ReadAsync(row.RelativePath, token);
        if (row.ContentHash != content.ContentHash || row.ExtractionKey is not null && row.ExtractionKey != content.ExtractionKey)
            throw new ResourceAccessDeniedException();
        if (string.IsNullOrWhiteSpace(content.Text)) return null;
        IReadOnlyList<SourceFragment> fragments;
        if (row.ExtractionKey is not null)
        {
            var stored = await catalog.ReadFragmentsAsync(userId, row.Id, token);
            if (stored.Count == 0) throw new ResourceAccessDeniedException();
            fragments = stored.Select(fragment => new SourceFragment(fragment.Text, fragment.Ordinal,
                fragment.Id, fragment.Page, fragment.Section, fragment.Origin)).ToArray();
        }
        else fragments = content.Fragments.Select((fragment, ordinal) =>
            new SourceFragment(fragment.Text, ordinal, Page: fragment.Page, Section: fragment.Section, Origin: fragment.Origin)).ToArray();
        return new(row.RelativePath, content.Text, row.Id, content.ContentHash, row.AccessVersion, userId,
            fragments, row.ExtractionKey, row.ModifiedAtUtc, IndexAccess: DocumentIndexAccessSnapshot.From(row), VersionFamilyId: row.VersionFamilyId);
    }
}
