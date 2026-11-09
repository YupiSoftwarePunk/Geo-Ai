using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Jobs;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Entities;
namespace doc_reader.Application.Services;

public sealed class DocumentProcessingService(IDocumentCatalogStore documents, IDocumentProcessingStore store,
    IProcessingJobStore jobs, IDocumentContentReader reader, IDocumentIndex index, IInferenceExecutor executor)
{
    public Task<ProcessingJobResponse> RefreshAsync(Guid actorId, Guid documentId, Guid? sourceId, string requestId, CancellationToken token) =>
        executor.ExecuteAsync(async cancellation =>
        {
            var entry = await documents.FindAdministrationAsync(actorId, documentId, cancellation) ?? throw new ResourceAccessDeniedException();
            if (!entry.Document.IsEnabled) throw new ResourceAccessDeniedException();
            doc_reader.Application.Models.DocumentContentSnapshot content;
            try { content = await reader.ReadAsync(entry.Document.RelativePath, cancellation); }
            catch (Exception error) when (error is not DocumentExtractionException && error is (IOException or UnauthorizedAccessException or InvalidOperationException)) { throw new DocumentFileUnavailableException(); }
            if (string.IsNullOrWhiteSpace(content.Text)) throw new NoReadableDocumentsException("No readable text.");
            return ProcessingJobService.ToResponse(await store.RefreshAsync(actorId, documentId, sourceId, entry.Document.AccessVersion, content, requestId, cancellation));
        }, token);

    public Task<bool> RemoveAsync(Guid actorId, Guid documentId, string requestId, CancellationToken token) =>
        executor.ExecuteAsync(async cancellation =>
        {
            var document = await store.BeginRemovalAsync(actorId, documentId, requestId, cancellation);
            await index.RemoveAsync(documentId, ct => store.ValidateRemovalAsync(actorId, document, ct), cancellation);
            await store.FinishRemovalAsync(actorId, document, requestId, cancellation);
            return true;
        }, token);

    public async Task<bool> ProcessNextAsync(CancellationToken token)
    {
        var claim = await jobs.ClaimNextAsync(token);
        if (claim is null) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (claim.DeadlineAtUtc.HasValue) deadline.CancelAfter(TimeSpan.FromTicks(Math.Max(0, (claim.DeadlineAtUtc.Value - DateTime.UtcNow).Ticks)));
        token = deadline.Token;
        ProcessingFailure? failure = null; int? count = null;
        var warnings = new List<ProcessingWarning>();
        try
        {
            var document = await store.ReadWorkAsync(claim, token);
            await store.SetStageAsync(claim, ProcessingJobStage.Extracting, token);
            var snapshot = await reader.ReadAsync(document.Source, ct => store.SetStageAsync(claim, ProcessingJobStage.Chunking, ct), token);
            if (snapshot.ContentHash != claim.ContentHash || snapshot.ExtractionKey != claim.ExtractionKey) throw new DocumentFileChangedException();
            if (string.IsNullOrWhiteSpace(snapshot.Text) || snapshot.Fragments.Count == 0)
                throw new NoReadableDocumentsException("No readable text.");
            foreach (var warning in snapshot.Extraction?.Warnings ?? [])
                warnings.Add(warning.Code switch
                {
                    "MissingLocationMetadata" => ProcessingWarning.MissingLocationMetadata,
                    "PossibleOcrRequired" => ProcessingWarning.PossibleOcrRequired,
                    _ => ProcessingWarning.ExtractionWarning
                });
            document = document with { Text = snapshot.Text };
            await store.SetStageAsync(claim, ProcessingJobStage.Indexing, token);
            count = await index.IndexAsync(document, ct => store.ValidateWorkAsync(claim, ct), token);
            await store.ValidateWorkAsync(claim, token);
        }
        catch (ResourceAccessDeniedException) { failure = ProcessingFailure.AccessRevoked; }
        catch (DocumentFileChangedException) { failure = ProcessingFailure.DocumentChanged; }
        catch (DocumentIndexException error) { failure = error.Failure; }
        catch (NoReadableDocumentsException) { failure = ProcessingFailure.NoReadableText; }
        catch (DocumentOcrRequiredException) { failure = ProcessingFailure.PossibleOcrRequired; }
        catch (InvalidOperationException) { failure = ProcessingFailure.ExtractionFailed; }
        catch (DocumentFileUnavailableException) { failure = ProcessingFailure.ExtractionFailed; }
        catch (DocumentTooLargeException) { failure = ProcessingFailure.ExtractionFailed; }
        catch (Exception) { failure = ProcessingFailure.ProcessingFailed; }
        // Also finish cancellation/shutdown; a crashed process is recovered by the expiry sweep.
        await jobs.CompleteAsync(claim, failure, failure.HasValue ? [] : warnings.Distinct().ToArray(), count, claim.ContentHash, claim.ExtractionKey, CancellationToken.None);
        return true;
    }
}
