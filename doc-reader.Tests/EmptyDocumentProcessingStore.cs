using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
namespace doc_reader.Tests;

internal sealed class EmptyDocumentProcessingStore : IDocumentProcessingStore
{
    public Task<ProcessingJob> EnqueueRefreshAsync(Guid actorId, Guid documentId, Guid? sourceId, string requestId, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task<SourceDocument> PublishRefreshAsync(ProcessingJobClaim claim, DocumentContentSnapshot snapshot, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task ValidateRemovalAsync(Guid actorId, SourceDocument document, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task RemoveIndexExclusiveAsync(Guid actorId, Guid documentId, string requestId, Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task<bool> RecoverIndexRemovalAsync(Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token) => Task.FromResult(false);
    public Task DeleteSourceAsync(Guid actorId, Guid documentId, string requestId, Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task<bool> RecoverSourceDeletionAsync(Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token) => Task.FromResult(false);
    public Task<SourceDocument> ReadWorkAsync(ProcessingJobClaim claim, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task ValidateWorkAsync(ProcessingJobClaim claim, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task ValidateSourceAsync(ProcessingJobClaim claim, string contentHash, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task SetStageAsync(ProcessingJobClaim claim, ProcessingJobStage stage, CancellationToken token) => throw new ResourceAccessDeniedException();
    public Task RecoverExpiredAsync(DateTime cutoff, CancellationToken token) => Task.CompletedTask;
}
