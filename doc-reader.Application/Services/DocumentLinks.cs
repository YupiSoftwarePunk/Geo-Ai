using doc_reader.Application.DTO.Documents;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Services;

public static class DocumentLinks
{
    public static string DisplayName(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new ResourceAccessDeniedException();
        return source.Replace('\\', '/').Split('/').Last();
    }

    public static IReadOnlyList<DocumentLinkResponse> FromSources(IReadOnlyList<string> sources, IReadOnlyList<SourceDocument> documents,
        IReadOnlyList<DocumentFragmentReference>? fragments = null)
    {
        var links = new List<DocumentLinkResponse>();
        foreach (var source in sources.Distinct(StringComparer.Ordinal))
        {
            var matches = documents.Where(document => document.Source == source).ToArray();
            if (matches.Length == 0) throw new ResourceAccessDeniedException();
            var ids = matches.Where(document => document.DocumentId.HasValue).Select(document => document.DocumentId!.Value).Distinct().ToArray();
            if (ids.Length > 1 || ids.Contains(Guid.Empty)) throw new ResourceAccessDeniedException();
            // Unregistered data cannot become a download link. The real document library rejects such scopes.
            if (ids.Length == 1) links.Add(new(ids[0], DisplayName(source)));
        }
        fragments ??= [];
        if (fragments.Any(fragment => !links.Any(link => link.DocumentId == fragment.DocumentId))) throw new ResourceAccessDeniedException();
        foreach (var fragment in fragments)
        {
            var document = documents.First(candidate => candidate.DocumentId == fragment.DocumentId);
            var hash = document.ContentHash ?? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(document.Text)));
            if (fragment.ContentHash != hash || fragment.ExtractionKey != document.ExtractionKey) throw new ResourceAccessDeniedException();
            if (document.Fragments is not null && !document.Fragments.Any(known => known.Ordinal == fragment.Ordinal &&
                known.FragmentId == fragment.FragmentId && known.Page == fragment.Page && known.Section == fragment.Section))
                throw new ResourceAccessDeniedException();
        }
        return links.DistinctBy(link => link.DocumentId).OrderBy(link => link.DocumentId).Select(link => link with
        {
            Fragments = fragments.Where(fragment => fragment.DocumentId == link.DocumentId).Select(ToResponse).Distinct().ToArray()
        }).ToArray();
    }

    public static IReadOnlyList<DocumentFragmentReferenceResponse> ForVersion(Document document, IReadOnlyList<DocumentFragmentReference> fragments) =>
        fragments.Where(fragment => fragment.DocumentId == document.Id && fragment.ContentHash == document.ContentHash &&
            fragment.ExtractionKey == document.ExtractionKey).Select(ToResponse).Distinct().ToArray();

    private static DocumentFragmentReferenceResponse ToResponse(DocumentFragmentReference fragment)
    {
        if (fragment.DocumentId == Guid.Empty || fragment.ChunkId == Guid.Empty || fragment.FragmentId == Guid.Empty ||
            fragment.Ordinal < 0 || fragment.Page is <= 0) throw new ResourceAccessDeniedException();
        return new(fragment.ChunkId, fragment.FragmentId, fragment.Ordinal, fragment.Page, fragment.Section,
            fragment.ContentHash, fragment.ExtractionKey, fragment.ModifiedAtUtc, fragment.IsTruncated);
    }
}
