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

    private static DocumentResponse ToResponse(DocumentCatalogEntry entry)
    {
        var document = entry.Document;
        var job = entry.LastJob;
        return new(document.Id, document.FileName?.Replace('\\', '/').Split('/').Last(), document.Id.ToString(),
            document.MediaType, document.SizeBytes, document.ModifiedAtUtc.HasValue ? new DateTimeOffset(document.ModifiedAtUtc.Value) : null,
            document.OwnerId, null, document.ContentHash, document.IsEnabled, job?.Status switch
            {
                null => null,
                ProcessingJobState.Queued => ProcessingStatus.Queued,
                ProcessingJobState.Processing => ProcessingStatus.Processing,
                ProcessingJobState.Succeeded => ProcessingStatus.Succeeded,
                ProcessingJobState.SucceededWithWarnings => ProcessingStatus.SucceededWithWarnings,
                _ => ProcessingStatus.Failed
            }, job?.Id, job?.Warnings.Select(warning => warning switch
            {
                nameof(ProcessingWarning.ExtractionWarning) => new ProcessingIssue("extraction_warning", "При извлечении текста возникло предупреждение."),
                nameof(ProcessingWarning.MissingLocationMetadata) => new ProcessingIssue("missing_location_metadata", "Нет сведений о странице или разделе."),
                _ => new ProcessingIssue("processing_warning", "Обработка завершилась с предупреждением.")
            }).Distinct().ToArray() ?? [], job?.Failure is null ? null : Failure(job.Failure.Value));
    }

    private static ProcessingIssue Failure(ProcessingFailure failure) => failure switch
    {
        ProcessingFailure.ExtractionFailed => new("extraction_failed", "Не удалось извлечь текст."),
        ProcessingFailure.NoReadableText => new("no_readable_text", "В документе нет доступного текста."),
        ProcessingFailure.DocumentChanged => new("document_changed", "Документ изменился во время обработки."),
        ProcessingFailure.AccessRevoked => new("access_revoked", "Доступ для обработки отозван."),
        ProcessingFailure.EmbeddingUnavailable => new("embedding_unavailable", "Сервис векторизации недоступен."),
        ProcessingFailure.IndexUnavailable => new("index_unavailable", "Индекс недоступен."),
        _ => new("processing_failed", "Не удалось обработать документ.")
    };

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
