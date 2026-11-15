using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IProcessingJobStore
{
    Task<IReadOnlyList<ProcessingJob>> ListManagedAsync(Guid actorId, int offset, int limit, CancellationToken token);
    Task<ProcessingJob?> FindManagedAsync(Guid actorId, Guid jobId, CancellationToken token);
    Task<IReadOnlyList<DocumentProcessingAttempt>> ListManagedDocumentAttemptsAsync(Guid actorId, Guid documentId, int offset, int limit, CancellationToken token) =>
        throw new NotSupportedException("Document processing history is not configured.");
    Task<IReadOnlyList<DocumentFileVersion>> ListDocumentFileVersionsAsync(Guid documentId, int offset, int limit, CancellationToken token) =>
        throw new NotSupportedException("Document versions are not configured.");
    Task<ProcessingJob> EnqueueAsync(Guid actorId, Guid documentId, Guid? sourceId, Guid? retryJobId, string requestId, CancellationToken token);
    Task<ProcessingJob> EnqueueRefreshAsync(Guid actorId, Guid documentId, Guid? sourceId, string requestId, CancellationToken token);
    Task<ProcessingJobClaim?> ClaimNextAsync(CancellationToken token);
    Task<ProcessingJob> CompleteAsync(ProcessingJobClaim claim, ProcessingFailure? failure, IReadOnlyList<ProcessingWarning> warnings,
        int? indexedFragments, string? observedContentHash, string? observedExtractionKey, CancellationToken token);
    // The operation is still fenced by its original claim. The reason is safe,
    // server-generated metadata and must never be supplied by a client.
    Task<ProcessingJob> CompleteInterruptedAsync(ProcessingJobClaim claim, ProcessingInterruption reason,
        string? observedContentHash, string? observedExtractionKey, CancellationToken token) =>
        CompleteAsync(claim, ProcessingFailure.ProcessingFailed, [], null, observedContentHash, observedExtractionKey, token);
}
