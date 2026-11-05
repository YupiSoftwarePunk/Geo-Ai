using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Tests;

internal class EmptyDocumentCatalogStore : IDocumentCatalogStore
{
    public virtual Task<IReadOnlyList<Document>> ReadableAsync(Guid userId, CancellationToken token) => Task.FromResult<IReadOnlyList<Document>>([]);
    public virtual Task<IReadOnlyList<Document>> ReadReferenceDocumentsAsync(Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken token) => Task.FromResult<IReadOnlyList<Document>>([]);
    public Task<IReadOnlyList<DocumentCatalogEntry>> ListReadableAsync(Guid userId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<DocumentCatalogEntry>>([]);
    public virtual Task<DocumentCatalogEntry?> FindReadableAsync(Guid userId, Guid documentId, CancellationToken token) => Task.FromResult<DocumentCatalogEntry?>(null);
    public virtual Task<IReadOnlyList<DocumentCatalogEntry>> ListAdministrationAsync(Guid actorId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<DocumentCatalogEntry>>([]);
    public virtual Task<DocumentCatalogEntry?> FindAdministrationAsync(Guid actorId, Guid documentId, CancellationToken token) => Task.FromResult<DocumentCatalogEntry?>(null);
    public virtual Task ValidateAsync(Guid userId, IReadOnlyList<SourceDocument> documents, CancellationToken token) => documents.Count == 0 ? Task.CompletedTask : throw new ResourceAccessDeniedException();
    public Task EnsureReadableAsync(Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken token) => ids.Count == 0 ? Task.CompletedTask : throw new ResourceAccessDeniedException();
    public virtual Task<bool> IsSystemAdministratorAsync(Guid userId, CancellationToken token) => Task.FromResult(false);
    public Task RegisterAsync(Guid actorId, Document document, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task ReplaceAccessAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null) => throw new ResourceAccessDeniedException();
    public Task SetEnabledAsync(Guid actorId, Guid documentId, bool enabled, string requestId, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task<Document> GetForAdministrationAsync(Guid actorId, Guid documentId, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task RefreshAsync(Guid actorId, Guid documentId, DocumentContentSnapshot content, string requestId, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task<DocumentCatalogEntry> ReplaceSourcesAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> sourceIds, string requestId, CancellationToken token) => throw new ResourceAccessDeniedException();
    public virtual Task<IReadOnlyList<DocumentFragment>> ReadFragmentsAsync(Guid userId, Guid documentId, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task SetOwnerAsync(Guid actorId, Guid documentId, Guid ownerId, string requestId, CancellationToken token) => throw new ResourceAccessDeniedException();
}
