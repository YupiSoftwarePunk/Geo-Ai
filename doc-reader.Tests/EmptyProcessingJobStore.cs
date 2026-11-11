using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Tests;

internal sealed class EmptyProcessingJobStore : IProcessingJobStore
{
    public Task<IReadOnlyList<ProcessingJob>> ListManagedAsync(Guid actorId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<ProcessingJob>>([]);
    public Task<ProcessingJob?> FindManagedAsync(Guid actorId, Guid jobId, CancellationToken token) => Task.FromResult<ProcessingJob?>(null);
    public Task<ProcessingJob> EnqueueAsync(Guid actorId, Guid documentId, Guid? sourceId, Guid? retryJobId, string requestId, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task<ProcessingJob> EnqueueRefreshAsync(Guid actorId, Guid documentId, Guid? sourceId, string requestId, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task<ProcessingJobClaim?> ClaimNextAsync(CancellationToken token) => throw new NotSupportedException();
    public Task<ProcessingJob> CompleteAsync(ProcessingJobClaim claim, ProcessingFailure? failure, IReadOnlyList<ProcessingWarning> warnings,
        int? indexedFragments, string? observedContentHash, string? observedExtractionKey, CancellationToken token) => throw new NotSupportedException();
}
