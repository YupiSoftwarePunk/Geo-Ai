using doc_reader.Application.DTO.Documents;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;

namespace doc_reader.Application.Services;

public static class DocumentLinks
{
    public static string DisplayName(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new ResourceAccessDeniedException();
        return source.Replace('\\', '/').Split('/').Last();
    }

    public static IReadOnlyList<DocumentLinkResponse> FromSources(IReadOnlyList<string> sources, IReadOnlyList<SourceDocument> documents)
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
        return links.DistinctBy(link => link.DocumentId).OrderBy(link => link.DocumentId).ToArray();
    }
}
