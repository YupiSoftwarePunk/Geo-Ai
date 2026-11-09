using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
namespace doc_reader.Application.Contracts;

public interface IDocumentProcessingStore
{
    Task<ProcessingJob> RefreshAsync(Guid actorId, Guid documentId, Guid? sourceId, long version, DocumentContentSnapshot content, string requestId, CancellationToken token);
    Task<SourceDocument> BeginRemovalAsync(Guid actorId, Guid documentId, string requestId, CancellationToken token);
    Task ValidateRemovalAsync(Guid actorId, SourceDocument document, CancellationToken token);
    Task FinishRemovalAsync(Guid actorId, SourceDocument document, string requestId, CancellationToken token);
    Task<SourceDocument> ReadWorkAsync(ProcessingJobClaim claim, CancellationToken token);
    Task ValidateWorkAsync(ProcessingJobClaim claim, CancellationToken token);
    Task SetStageAsync(ProcessingJobClaim claim, ProcessingJobStage stage, CancellationToken token);
    Task RecoverExpiredAsync(DateTime cutoff, CancellationToken token);
}
