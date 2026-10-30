using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;

namespace doc_reader.Application.Services;

public sealed class DocumentDownloadService(IDocumentCatalogStore store, IDocumentFileReader files)
{
    public async Task<DocumentFileSnapshot?> DownloadAsync(Guid userId, Guid documentId, CancellationToken token)
    {
        try
        {
            var entry = await store.FindReadableAsync(userId, documentId, token);
            if (entry is null) return null;
            var document = entry.Document;
            SourceDocument[] scope = [new(document.RelativePath, "", document.Id, document.ContentHash, document.AccessVersion, userId)];
            await store.ValidateAsync(userId, scope, token);
            var file = await files.ReadAsync(document.RelativePath, token);
            if (file is null || file.ContentHash != document.ContentHash) return null;
            // A saved link is not a grant: check live ACL, departments and version again after file I/O.
            await store.ValidateAsync(userId, scope, token);
            return file;
        }
        catch (ResourceAccessDeniedException) { return null; }
    }
}
