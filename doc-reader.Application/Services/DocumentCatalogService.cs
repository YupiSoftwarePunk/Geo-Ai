using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Entities;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Processing;
using doc_reader.Application.Models;
using doc_reader.Application.Options;

namespace doc_reader.Application.Services;

public sealed class DocumentCatalogService(IDocumentCatalogStore store, IDocumentContentReader reader)
{
    public async Task<PageResult<DocumentResponse>> ListAsync(Guid userId, ListPageRequest page, PaginationOptions pagination, CancellationToken token)
    {
        var limit = pagination.GetLimit(page.Limit);
        var entries = await store.ListReadableAsync(userId, page.Offset, limit + 1, token);
        return PageResult.FromOffset(entries.Select(ToResponse).ToArray(), limit, page.Offset);
    }

    public async Task<DocumentResponse?> GetAsync(Guid userId, Guid documentId, CancellationToken token)
    {
        var entry = await store.FindReadableAsync(userId, documentId, token);
        return entry is null ? null : ToResponse(entry);
    }

    // Server-side table analysis must use the same live document ACL as document reads.
    public async Task<System.Text.Json.JsonElement?> ReadSpreadsheetAsync(Guid userId, Guid documentId, CancellationToken token)
    {
        var entry = await store.FindReadableAsync(userId, documentId, token);
        if (entry is null) throw new ResourceAccessDeniedException();
        if (entry.Document.SpreadsheetData is null) return null;
        using var data = System.Text.Json.JsonDocument.Parse(entry.Document.SpreadsheetData);
        var result = data.RootElement.Clone();
        var document = entry.Document;
        await store.ValidateAsync(userId, [new(document.RelativePath, "", document.Id, document.ContentHash,
            document.AccessVersion, userId, ExtractionKey: document.ExtractionKey, RequireExtractionKey: true)], token);
        return result;
    }

    public async Task<PageResult<DocumentAdministrationResponse>> ListAdministrationAsync(Guid actorId, ListPageRequest page, PaginationOptions pagination, CancellationToken token)
    {
        var limit = pagination.GetLimit(page.Limit);
        var entries = await store.ListAdministrationAsync(actorId, page.Offset, limit + 1, token);
        return PageResult.FromOffset(entries.Select(ToAdministrationResponse).ToArray(), limit, page.Offset);
    }

    public async Task<DocumentAdministrationResponse?> GetAdministrationAsync(Guid actorId, Guid documentId, CancellationToken token)
    {
        var entry = await store.FindAdministrationAsync(actorId, documentId, token);
        return entry is null ? null : ToAdministrationResponse(entry);
    }

    private static DocumentAdministrationResponse ToAdministrationResponse(DocumentCatalogEntry entry) =>
        new(ToResponse(entry), new AccessPolicy(entry.Document.Users.Select(access => access.UserId).Distinct().Order().ToArray(),
            entry.Document.Groups.Select(access => access.GroupId).Distinct().Order().ToArray()),
            entry.Document.KnowledgeSources.Select(link => link.KnowledgeSourceId).Distinct().Order().ToArray())
        { VersionFamilyId = entry.Document.VersionFamilyId };

    private static DocumentResponse ToResponse(DocumentCatalogEntry entry)
    {
        var document = entry.Document;
        var job = entry.LastJob;
        return new(document.Id, document.FileName?.Replace('\\', '/').Split('/').Last(), document.Id.ToString(),
            document.MediaType, document.SizeBytes, document.ModifiedAtUtc.HasValue ? new DateTimeOffset(document.ModifiedAtUtc.Value) : null,
            document.OwnerId, null, document.ContentHash, document.IsEnabled, job is null ? null : ProcessingResultMapper.Status(job.Status),
            job?.Id, job?.Warnings.Select(ProcessingResultMapper.Warning).Distinct().ToArray() ?? [],
            job?.Failure is null ? null : ProcessingResultMapper.Failure(job.Failure.Value));
    }

    public Task<Document> RegisterAsync(Guid actorId, Guid ownerId, string relativePath,
        IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, IReadOnlyCollection<Guid>? sourceIds = null) =>
        RegisterCoreAsync(actorId, ownerId, relativePath, users, groups, requestId, token, sourceIds, null);

    public Task<Document> RegisterSelectedAsync(Guid actorId, DocumentFileSelection selection, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, IReadOnlyCollection<Guid> sourceIds, string requestId, CancellationToken token, Guid? versionFamilyId = null) =>
        RegisterCoreAsync(actorId, actorId, selection.RelativePath, users, groups, requestId, token, sourceIds, selection, versionFamilyId);

    private async Task<Document> RegisterCoreAsync(Guid actorId, Guid ownerId, string relativePath,
        IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token,
        IReadOnlyCollection<Guid>? sourceIds, DocumentFileSelection? selection, Guid? versionFamilyId = null)
    {
        await AuthorizeAsync(actorId, token);
        if (ownerId == Guid.Empty) throw new ArgumentException("Owner ID is required.");
        ValidateIds(users, groups);
        if (sourceIds?.Any(id => id == Guid.Empty) == true) throw new ArgumentException("Source IDs must be non-empty UUIDs.");
        relativePath = relativePath.Replace('\\', '/');
        DocumentContentSnapshot content;
        try { content = await reader.ReadAsync(relativePath, token); }
        catch (Exception error) when (selection is not null && error is not DocumentExtractionException && error is (IOException or UnauthorizedAccessException or InvalidOperationException))
        { throw new DocumentFileUnavailableException(); }
        if (selection is not null && (content.SizeBytes != selection.SizeBytes || content.ModifiedAtUtc != selection.ModifiedAtUtc))
            throw new DocumentFileChangedException();
        if (string.IsNullOrWhiteSpace(content.Text)) throw new NoReadableDocumentsException("The document has no readable text.");
        var document = new Document
        {
            OwnerId = ownerId,
            RelativePath = relativePath,
            ContentHash = content.ContentHash,
            VersionFamilyId = versionFamilyId,
            KnowledgeSources = (sourceIds ?? []).Distinct().Select(id => new DocumentKnowledgeSource { KnowledgeSourceId = id }).ToList()
        };
        content.ApplyTo(document);
        await store.RegisterAsync(actorId, document, users, groups, requestId, token);
        return document;
    }

    public async Task<AccessPolicy> ReplaceAccessAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null)
    {
        expectedAccess?.Validate();
        await AuthorizeAsync(actorId, token);
        ValidateIds(users, groups);
        var access = new AccessPolicy(users.Distinct().Order().ToArray(), groups.Distinct().Order().ToArray());
        await store.ReplaceAccessAsync(actorId, documentId, access.UserIds, access.GroupIds, requestId, token, expectedAccess);
        return access;
    }

    public async Task SetEnabledAsync(Guid actorId, Guid documentId, bool enabled, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || documentId == Guid.Empty || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid document state change.");
        // The store holds the live role, source assignments and document until commit.
        await store.SetEnabledAsync(actorId, documentId, enabled, requestId, token);
    }

    public async Task<DocumentAdministrationResponse> SetVersionFamilyAsync(Guid actorId, Guid documentId, Guid? familyId, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || documentId == Guid.Empty || familyId == Guid.Empty || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid document version family.");
        await AuthorizeAsync(actorId, token);
        await store.SetVersionFamilyAsync(actorId, documentId, familyId, requestId, token);
        return await GetAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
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

    public async Task<DocumentAdministrationResponse> ReplaceSourcesAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> sourceIds, string requestId, CancellationToken token)
    {
        await AuthorizeAsync(actorId, token);
        if (actorId == Guid.Empty || documentId == Guid.Empty || sourceIds is null || sourceIds.Any(id => id == Guid.Empty) ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64) throw new ArgumentException("Invalid document sources.");
        return ToAdministrationResponse(await store.ReplaceSourcesAsync(actorId, documentId, sourceIds.Distinct().Order().ToArray(), requestId, token));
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
