using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Application.DTO.Jobs;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Processing;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Options;

namespace doc_reader.Application.Services;

public sealed class ProcessingJobService(IProcessingJobStore store, IDocumentCatalogStore? documents = null)
{
    public async Task<PageResult<ProcessingJobResponse>> ListAsync(Guid actorId, ListPageRequest page, PaginationOptions pagination, CancellationToken token)
    {
        var limit = pagination.GetLimit(page.Limit);
        var jobs = await store.ListManagedAsync(actorId, page.Offset, limit + 1, token);
        return PageResult.FromOffset(jobs.Select(ToResponse).ToArray(), limit, page.Offset);
    }

    public async Task<ProcessingJobResponse?> GetAsync(Guid actorId, Guid jobId, CancellationToken token)
    {
        var job = await store.FindManagedAsync(actorId, jobId, token);
        return job is null ? null : ToResponse(job);
    }

    public async Task<ProcessingJobResponse> CreateAsync(Guid actorId, CreateProcessingJobRequest request, string requestId, CancellationToken token)
    {
        ValidateRequest(actorId, requestId);
        if (request.DocumentId == Guid.Empty || request.KnowledgeSourceId == Guid.Empty) throw new ArgumentException("Invalid processing request.");
        return ToResponse(await store.EnqueueAsync(actorId, request.DocumentId, request.KnowledgeSourceId, null, requestId, token));
    }

    public async Task<ProcessingJobResponse> RetryAsync(Guid actorId, Guid jobId, string requestId, CancellationToken token)
    {
        ValidateRequest(actorId, requestId);
        var job = await store.FindManagedAsync(actorId, jobId, token) ?? throw new ResourceAccessDeniedException();
        return ToResponse(await store.EnqueueAsync(actorId, job.DocumentId, job.KnowledgeSourceId, job.Id, requestId, token));
    }

    public async Task<PageResult<DocumentProcessingAttemptResponse>> ListDocumentAttemptsAsync(Guid actorId, Guid documentId,
        ListPageRequest page, PaginationOptions pagination, CancellationToken token)
    {
        var catalog = documents ?? throw new InvalidOperationException("Document catalog is unavailable.");
        var entry = await catalog.FindAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
        var limit = pagination.GetLimit(page.Limit);
        var jobs = await store.ListManagedDocumentAttemptsAsync(actorId, documentId, page.Offset, limit + 1, token);
        var current = await catalog.FindAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
        if (current.Document.AccessVersion != entry.Document.AccessVersion) throw new ResourceAccessDeniedException();
        return PageResult.FromOffset(jobs.Select(ToAttemptResponse).ToArray(), limit, page.Offset);
    }

    public async Task<PageResult<DocumentFileVersionResponse>> ListDocumentFileVersionsAsync(Guid actorId, Guid documentId,
        ListPageRequest page, PaginationOptions pagination, CancellationToken token)
    {
        var catalog = documents ?? throw new InvalidOperationException("Document catalog is unavailable.");
        var entry = await catalog.FindAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
        var limit = pagination.GetLimit(page.Limit);
        var versions = await store.ListDocumentFileVersionsAsync(documentId, page.Offset, limit + 1, token);
        var current = await catalog.FindAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
        if (current.Document.AccessVersion != entry.Document.AccessVersion) throw new ResourceAccessDeniedException();
        return PageResult.FromOffset(versions.Select(version => new DocumentFileVersionResponse(version.ContentHash, version.SizeBytes,
            new DateTimeOffset(version.CreatedAtUtc), version.ContentHash == current.Document.ContentHash)).ToArray(), limit, page.Offset);
    }

    public async Task<DocumentProcessingStatusResponse> GetDocumentStatusAsync(Guid actorId, Guid documentId, CancellationToken token)
    {
        var catalog = documents ?? throw new InvalidOperationException("Document catalog is unavailable.");
        var entry = await catalog.FindAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
        var latest = await store.ListManagedDocumentAttemptsAsync(actorId, documentId, 0, 1, token);
        var current = await catalog.FindAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
        if (current.Document.AccessVersion != entry.Document.AccessVersion) throw new ResourceAccessDeniedException();
        return new(documentId, current.Document.IsEnabled, current.Document.ContentHash,
            latest.Count == 0 ? null : ToAttemptResponse(latest[0]));
    }

    public async Task<ProcessingJobResponse> RetryDocumentAsync(Guid actorId, Guid documentId, string requestId, CancellationToken token)
    {
        ValidateRequest(actorId, requestId);
        var catalog = documents ?? throw new InvalidOperationException("Document catalog is unavailable.");
        _ = await catalog.FindAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
        var latest = await store.ListManagedDocumentAttemptsAsync(actorId, documentId, 0, 1, token);
        if (latest.Count == 0 || latest[0].Job.Status != ProcessingJobState.Failed) throw new ProcessingJobConflictException();
        return await RetryAsync(actorId, latest[0].Job.Id, requestId, token);
    }

    private static DocumentProcessingAttemptResponse ToAttemptResponse(DocumentProcessingAttempt item) =>
        new(ToResponse(item.Job), item.InputContentHash, item.OutputContentHash, item.OutputExtractionKey);

    public static ProcessingJobResponse ToResponse(ProcessingJob job) => new(job.Id, JobKind.DocumentIndexing, job.DocumentId,
        ProcessingResultMapper.Status(job.Status), job.Attempt, new(job.CreatedAtUtc),
        job.StartedAtUtc.HasValue ? new DateTimeOffset(job.StartedAtUtc.Value) : null,
        job.FinishedAtUtc.HasValue ? new DateTimeOffset(job.FinishedAtUtc.Value) : null,
        job.Warnings.Select(ProcessingResultMapper.Warning).Distinct().ToArray(), job.Failure.HasValue ? ProcessingResultMapper.Failure(job.Failure.Value) : null,
        job.Stage switch
        {
            ProcessingJobStage.Extracting => JobStage.Extracting,
            ProcessingJobStage.Chunking => JobStage.Chunking,
            ProcessingJobStage.Indexing => JobStage.Indexing,
            _ => null
        });

    private static void ValidateRequest(Guid actorId, string requestId)
    {
        if (actorId == Guid.Empty || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64) throw new ArgumentException("Invalid processing request.");
    }

    public Task<ProcessingJob> EnqueueAsync(Guid actorId, Guid documentId, Guid sourceId, Guid? retryJobId, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || documentId == Guid.Empty || sourceId == Guid.Empty || retryJobId == Guid.Empty ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64) throw new ArgumentException("Invalid processing request.");
        return store.EnqueueAsync(actorId, documentId, sourceId, retryJobId, requestId, token);
    }

    public Task<ProcessingJob> CompleteAsync(ProcessingJobClaim claim, ProcessingFailure? failure, IReadOnlyList<ProcessingWarning> warnings,
        int? indexedFragments, string? observedContentHash, string? observedExtractionKey, CancellationToken token)
    {
        if (claim.JobId == Guid.Empty || claim.Token == Guid.Empty || failure.HasValue && !Enum.IsDefined(failure.Value) ||
            warnings.Any(warning => !Enum.IsDefined(warning)) || (!failure.HasValue &&
            (indexedFragments is null or < 0 || !IsHash(observedContentHash) || !IsHash(observedExtractionKey))))
            throw new ArgumentException("Invalid processing result.");
        return store.CompleteAsync(claim, failure, warnings, indexedFragments, observedContentHash, observedExtractionKey, token);
    }

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
