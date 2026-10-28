using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Services;

public sealed class ProcessingJobService(IProcessingJobStore store)
{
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
