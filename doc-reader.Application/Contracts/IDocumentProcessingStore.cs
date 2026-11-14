using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
namespace doc_reader.Application.Contracts;

public interface IDocumentProcessingStore
{
    Task<ProcessingJob> EnqueueRefreshAsync(Guid actorId, Guid documentId, Guid? sourceId, string requestId, CancellationToken token);
    Task<SourceDocument> PublishRefreshAsync(ProcessingJobClaim claim, DocumentContentSnapshot snapshot, CancellationToken token);
    Task ValidateRemovalAsync(Guid actorId, SourceDocument document, CancellationToken token);
    Task RemoveIndexExclusiveAsync(Guid actorId, Guid documentId, string requestId,
        Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token);
    Task<bool> RecoverIndexRemovalAsync(Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token);
    Task DeleteSourceAsync(Guid actorId, Guid documentId, string requestId, Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token);
    Task<bool> RecoverSourceDeletionAsync(Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token);
    Task<SourceDocument> ReadWorkAsync(ProcessingJobClaim claim, CancellationToken token);
    Task ValidateWorkAsync(ProcessingJobClaim claim, CancellationToken token);
    Task ValidateSourceAsync(ProcessingJobClaim claim, string contentHash, CancellationToken token);
    Task SetStageAsync(ProcessingJobClaim claim, ProcessingJobStage stage, CancellationToken token);
    Task RecoverExpiredAsync(DateTime cutoff, CancellationToken token);
}
