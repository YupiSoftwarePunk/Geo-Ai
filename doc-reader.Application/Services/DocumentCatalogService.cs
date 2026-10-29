using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Entities;
using doc_reader.Application.DTO.Agents;

namespace doc_reader.Application.Services;

public sealed class DocumentCatalogService(IDocumentCatalogStore store, IDocumentContentReader reader)
{
    public async Task<Document> RegisterAsync(Guid actorId, Guid ownerId, string relativePath,
        IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, IReadOnlyCollection<Guid>? sourceIds = null)
    {
        await AuthorizeAsync(actorId, token);
        if (ownerId == Guid.Empty) throw new ArgumentException("Owner ID is required.");
        ValidateIds(users, groups);
        if (sourceIds?.Any(id => id == Guid.Empty) == true) throw new ArgumentException("Source IDs must be non-empty UUIDs.");
        relativePath = relativePath.Replace('\\', '/');
        var content = await reader.ReadAsync(relativePath, token);
        if (string.IsNullOrWhiteSpace(content.Text)) throw new NoReadableDocumentsException("The document has no readable text.");
        var document = new Document
        {
            OwnerId = ownerId,
            RelativePath = relativePath,
            ContentHash = content.ContentHash,
            KnowledgeSources = (sourceIds ?? []).Distinct().Select(id => new DocumentKnowledgeSource { KnowledgeSourceId = id }).ToList()
        };
        content.ApplyTo(document);
        await store.RegisterAsync(actorId, document, users, groups, requestId, token);
        return document;
    }

    public async Task<AccessPolicy> ReplaceAccessAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token)
    {
        await AuthorizeAsync(actorId, token);
        ValidateIds(users, groups);
        var access = new AccessPolicy(users.Distinct().Order().ToArray(), groups.Distinct().Order().ToArray());
        await store.ReplaceAccessAsync(actorId, documentId, access.UserIds, access.GroupIds, requestId, token);
        return access;
    }

    public async Task SetEnabledAsync(Guid actorId, Guid documentId, bool enabled, string requestId, CancellationToken token)
    {
        await AuthorizeAsync(actorId, token);
        await store.SetEnabledAsync(actorId, documentId, enabled, requestId, token);
    }

    private async Task AuthorizeAsync(Guid actorId, CancellationToken token)
    {
        if (!await store.IsSystemAdministratorAsync(actorId, token)) throw new ResourceAccessDeniedException();
    }

    public async Task RefreshAsync(Guid actorId, Guid documentId, string requestId, CancellationToken token)
    {
        await AuthorizeAsync(actorId, token);
        var document = await store.GetForAdministrationAsync(actorId, documentId, token);
        var content = await reader.ReadAsync(document.RelativePath, token);
        if (string.IsNullOrWhiteSpace(content.Text)) throw new NoReadableDocumentsException("The document has no readable text.");
        await store.RefreshAsync(actorId, documentId, content, requestId, token);
    }

    public async Task ReplaceSourcesAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> sourceIds, string requestId, CancellationToken token)
    {
        await AuthorizeAsync(actorId, token);
        if (sourceIds.Any(id => id == Guid.Empty)) throw new ArgumentException("Source IDs must be non-empty UUIDs.");
        await store.ReplaceSourcesAsync(actorId, documentId, sourceIds.Distinct().ToArray(), requestId, token);
    }

    public async Task SetOwnerAsync(Guid actorId, Guid documentId, Guid ownerId, string requestId, CancellationToken token)
    {
        await AuthorizeAsync(actorId, token);
        if (ownerId == Guid.Empty) throw new ArgumentException("Owner ID is required.");
        await store.SetOwnerAsync(actorId, documentId, ownerId, requestId, token);
    }

    private static void ValidateIds(IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups)
    {
        if (users.Concat(groups).Any(id => id == Guid.Empty)) throw new ArgumentException("Access IDs must be non-empty UUIDs.");
    }
}
