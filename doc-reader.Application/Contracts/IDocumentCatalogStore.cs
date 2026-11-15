using doc_reader.Domain.Entities;
using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IDocumentCatalogStore
{
    Task<IReadOnlyList<Document>> ReadableAsync(Guid userId, CancellationToken token);
    Task<IReadOnlyList<Document>> ReadReferenceDocumentsAsync(Guid userId, IReadOnlyCollection<Guid> documentIds, CancellationToken token);
    Task<IReadOnlyList<DocumentCatalogEntry>> ListReadableAsync(Guid userId, int offset, int limit, CancellationToken token);
    Task<DocumentCatalogEntry?> FindReadableAsync(Guid userId, Guid documentId, CancellationToken token);
    Task<Document?> ReadSamplingSnapshotAsync(Guid userId, Guid documentId, int maxCharacters, CancellationToken token) =>
        throw new doc_reader.Application.Exceptions.FeatureNotConfiguredException();
    Task<byte[]?> ReadVersionBytesAsync(Guid documentId, string contentHash, CancellationToken token) =>
        throw new NotSupportedException("Document version download is not configured.");
    Task<bool> PruneOneVersionArchiveAsync(CancellationToken token) => Task.FromResult(false);
    Task<IReadOnlyList<DocumentCatalogEntry>> ListAdministrationAsync(Guid actorId, int offset, int limit, CancellationToken token);
    Task<DocumentCatalogEntry?> FindAdministrationAsync(Guid actorId, Guid documentId, CancellationToken token);
    Task ValidateAsync(Guid userId, IReadOnlyList<SourceDocument> documents, CancellationToken token);
    Task EnsureReadableAsync(Guid userId, IReadOnlyCollection<Guid> documentIds, CancellationToken token);
    Task<bool> IsSystemAdministratorAsync(Guid userId, CancellationToken token);
    Task RegisterAsync(Guid actorId, Document document, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token);
    Task ReplaceAccessAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null);
    Task SetEnabledAsync(Guid actorId, Guid documentId, bool enabled, string requestId, CancellationToken token);
    Task<Document> GetForAdministrationAsync(Guid actorId, Guid documentId, CancellationToken token);
    Task RefreshAsync(Guid actorId, Guid documentId, DocumentContentSnapshot content, string requestId, CancellationToken token);
    Task<DocumentCatalogEntry> ReplaceSourcesAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> sourceIds, string requestId, CancellationToken token);
    Task<IReadOnlyList<DocumentFragment>> ReadFragmentsAsync(Guid userId, Guid documentId, CancellationToken token);
    Task<IReadOnlyList<DocumentFragment>> ReadFragmentsBoundedAsync(Guid userId, Guid documentId, int maxFragments,
        int maxCharacters, CancellationToken token) => throw new doc_reader.Application.Exceptions.FeatureNotConfiguredException();
    Task SetOwnerAsync(Guid actorId, Guid documentId, Guid ownerId, string requestId, CancellationToken token);
    Task SetVersionFamilyAsync(Guid actorId, Guid documentId, Guid? familyId, string requestId, CancellationToken token) =>
        throw new NotSupportedException();
}
