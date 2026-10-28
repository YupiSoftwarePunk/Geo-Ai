using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IProcessingJobStore
{
    Task<ProcessingJob> EnqueueAsync(Guid actorId, Guid documentId, Guid sourceId, Guid? retryJobId, string requestId, CancellationToken token);
    Task<ProcessingJobClaim?> ClaimNextAsync(CancellationToken token);
    Task<ProcessingJob> CompleteAsync(ProcessingJobClaim claim, ProcessingFailure? failure, IReadOnlyList<ProcessingWarning> warnings,
        int? indexedFragments, string? observedContentHash, string? observedExtractionKey, CancellationToken token);
}
