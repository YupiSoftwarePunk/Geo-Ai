using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Jobs;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
namespace doc_reader.Application.Services;

public sealed class DocumentProcessingService(IDocumentCatalogStore documents, IDocumentProcessingStore store,
    IProcessingJobStore jobs, IDocumentContentReader reader, IDocumentIndex index, IDocumentSourceDeleter? sourceDeleter = null,
    IInferenceExecutor? executor = null)
{
    public async Task DeleteSourceAsync(Guid actorId, Guid documentId, string requestId, CancellationToken token)
    {
        _ = await documents.FindAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
        if (sourceDeleter is null || !sourceDeleter.IsSupported) throw new DocumentFileUnavailableException();
        await store.DeleteSourceAsync(actorId, documentId, requestId,
            (document, ct) => sourceDeleter.DeleteIfUnchangedAsync(document.Source, document.ContentHash!, ct), token);
    }

    public Task<bool> RecoverSourceDeletionAsync(CancellationToken token)
    {
        if (sourceDeleter is null || !sourceDeleter.IsSupported) return Task.FromResult(false);
        return store.RecoverSourceDeletionAsync((document, ct) => sourceDeleter.DeleteIfUnchangedAsync(document.Source, document.ContentHash!, ct), token);
    }
    public async Task<ProcessingJobResponse> RefreshAsync(Guid actorId, Guid documentId, Guid? sourceId, string requestId, CancellationToken token)
    {
        var entry = await documents.FindAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
        if (!entry.Document.IsEnabled) throw new ResourceAccessDeniedException();
        return ProcessingJobService.ToResponse(await store.EnqueueRefreshAsync(actorId, documentId, sourceId, requestId, token));
    }

    public async Task<bool> RemoveAsync(Guid actorId, Guid documentId, string requestId, CancellationToken token)
    {
        // Vector deletion does not invoke the model. Waiting for an inference slot
        // would block maintenance when model capacity is saturated.
        await store.RemoveIndexExclusiveAsync(actorId, documentId, requestId,
            (document, ct) => index.RemoveAsync(documentId, inner => store.ValidateRemovalAsync(actorId, document, inner), ct), token);
        return true;
    }

    public async Task<bool> ProcessNextAsync(CancellationToken token, Action? onQueuePolled = null)
    {
        token.ThrowIfCancellationRequested();
        // Do not claim or mutate a job if indexing admission cannot reserve
        // capacity for interactive requests.
        (executor ?? throw new FeatureNotConfiguredException()).ValidateIndexingConfiguration();
        var stopping = token;
        var claim = await jobs.ClaimNextAsync(token);
        onQueuePolled?.Invoke();
        if (claim is null) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (claim.DeadlineAtUtc.HasValue) deadline.CancelAfter(TimeSpan.FromTicks(Math.Max(0, (claim.DeadlineAtUtc.Value - DateTime.UtcNow).Ticks)));
        token = deadline.Token;
        ProcessingFailure? failure = null; int? count = null;
        ProcessingInterruption? interruption = null;
        var observedHash = claim.ContentHash; var observedKey = claim.ExtractionKey;
        var warnings = new List<ProcessingWarning>();
        try
        {
            var document = await store.ReadWorkAsync(claim, token);
            await store.SetStageAsync(claim, ProcessingJobStage.Extracting, token);
            var snapshot = await reader.ReadAsync(document.Source, ct => store.SetStageAsync(claim, ProcessingJobStage.Chunking, ct), token);
            if (string.IsNullOrWhiteSpace(snapshot.Text) || snapshot.Fragments.Count == 0)
                throw new NoReadableDocumentsException("No readable text.");
            foreach (var warning in snapshot.Extraction?.Warnings ?? [])
                warnings.Add(warning.Code switch
                {
                    "MissingLocationMetadata" => ProcessingWarning.MissingLocationMetadata,
                    "PossibleOcrRequired" => ProcessingWarning.PossibleOcrRequired,
                    _ => ProcessingWarning.ExtractionWarning
                });
            document = await store.PublishRefreshAsync(claim, snapshot, token);
            observedHash = snapshot.ContentHash; observedKey = snapshot.ExtractionKey;
            await store.SetStageAsync(claim, ProcessingJobStage.Indexing, token);
            count = await index.IndexAsync(document, ct => store.ValidateWorkAsync(claim, ct), token);
            await store.ValidateSourceAsync(claim, snapshot.ContentHash, token);
            await store.ValidateWorkAsync(claim, token);
        }
        catch (ResourceAccessDeniedException) { failure = ProcessingFailure.AccessRevoked; }
        catch (DocumentFileChangedException) { failure = ProcessingFailure.DocumentChanged; }
        catch (DocumentIndexException error) { failure = error.Failure; }
        catch (NoReadableDocumentsException) { failure = ProcessingFailure.NoReadableText; }
        catch (DocumentOcrRequiredException) { failure = ProcessingFailure.PossibleOcrRequired; }
        catch (DocumentExtractionException) { failure = ProcessingFailure.ExtractionFailed; }
        catch (DocumentFileUnavailableException) { failure = ProcessingFailure.ExtractionFailed; }
        catch (DocumentTooLargeException) { failure = ProcessingFailure.ExtractionFailed; }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested || deadline.IsCancellationRequested)
        {
            // An expired deadline takes precedence when it has already elapsed.
            interruption = claim.DeadlineAtUtc is { } expires && DateTime.UtcNow >= expires
                ? ProcessingInterruption.DeadlineExceeded : ProcessingInterruption.WorkerStopping;
            failure = ProcessingFailure.ProcessingFailed;
        }
        catch (Exception) { failure = ProcessingFailure.ProcessingFailed; }
        // Also finish cancellation/shutdown; a crashed process is recovered by the expiry sweep.
        if (interruption is { } reason)
            await jobs.CompleteInterruptedAsync(claim, reason, observedHash, observedKey, CancellationToken.None);
        else
            await jobs.CompleteAsync(claim, failure, failure.HasValue ? [] : warnings.Distinct().ToArray(), count, observedHash, observedKey, CancellationToken.None);
        return true;
    }

    public Task<bool> RecoverIndexRemovalAsync(CancellationToken token) =>
        store.RecoverIndexRemovalAsync((document, ct) => index.RemoveAsync(document.DocumentId!.Value,
            inner => store.ValidateRemovalAsync(document.RequestedByUserId!.Value, document, inner), ct), token);
}
