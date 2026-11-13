using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;

namespace doc_reader.Application.Services;

public sealed class DocumentDownloadService(IDocumentCatalogStore store, IDocumentFileReader files)
{
    public async Task<DocumentFileSnapshot?> DownloadVersionAsync(Guid userId, Guid documentId, string contentHash, CancellationToken token)
    {
        try
        {
            var entry = await store.FindReadableAsync(userId, documentId, token);
            if (entry is null) return null;
            var document = entry.Document;
            SourceDocument[] scope = [new(document.RelativePath, "", document.Id, document.ContentHash, document.AccessVersion, userId)];
            await store.ValidateAsync(userId, scope, token);
            var content = await store.ReadVersionBytesAsync(documentId, contentHash, token);
            if (content is null || Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content)) != contentHash) return null;
            await store.ValidateAsync(userId, scope, token);
            return new(content, contentHash, document.FileName ?? document.Id.ToString());
        }
        catch (ResourceAccessDeniedException) { return null; }
    }

    public async Task<DocumentFileSnapshot?> DownloadAsync(Guid userId, Guid documentId, CancellationToken token, DocumentVersion? expectedVersion = null)
    {
        try
        {
            var entry = await store.FindReadableAsync(userId, documentId, token);
            if (entry is null) return null;
            var document = entry.Document;
            if (expectedVersion is not null && (document.ContentHash != expectedVersion.ContentHash || document.ExtractionKey != expectedVersion.ExtractionKey)) return null;
            SourceDocument[] scope = [new(document.RelativePath, "", document.Id, document.ContentHash, document.AccessVersion, userId,
                ExtractionKey: expectedVersion?.ExtractionKey, RequireExtractionKey: expectedVersion is not null)];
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
