namespace doc_reader.Domain.Entities;

public enum ProcessingJobState { Queued, Processing, Succeeded, SucceededWithWarnings, Failed }
public enum ProcessingJobStage { Extracting, Chunking, Indexing }
public enum ProcessingFailure { ExtractionFailed, NoReadableText, DocumentChanged, AccessRevoked, EmbeddingUnavailable, IndexUnavailable, ProcessingFailed, PossibleOcrRequired }
public enum ProcessingWarning { ExtractionWarning, MissingLocationMetadata, PossibleOcrRequired }

public sealed class ProcessingJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DocumentId { get; set; }
    public Guid KnowledgeSourceId { get; set; }
    public Guid? RequestedByUserId { get; set; }
    public Guid? PreviousJobId { get; set; }
    public int Attempt { get; set; } = 1;
    public string Kind { get; set; } = "document_indexing";
    public ProcessingJobState Status { get; set; } = ProcessingJobState.Queued;
    public ProcessingJobStage? Stage { get; set; }
    public string ContentHash { get; set; } = "";
    public string ExtractionKey { get; set; } = "";
    public long DocumentAccessVersion { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? DeadlineAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    // Internal fencing credential; never part of the public job DTO or audit payload.
    public Guid? ClaimToken { get; set; }
    public string[] Warnings { get; set; } = [];
    public ProcessingFailure? Failure { get; set; }
    public int? IndexedFragments { get; set; }

    public void Start(Guid token, DateTime now)
    {
        if (Status != ProcessingJobState.Queued || token == Guid.Empty) throw new InvalidOperationException("Job is not queued.");
        Status = ProcessingJobState.Processing; ClaimToken = token; StartedAtUtc = now;
    }

    public void SetStage(ProcessingJobStage stage)
    {
        if (Status != ProcessingJobState.Processing || !Enum.IsDefined(stage))
            throw new InvalidOperationException("Stage requires a processing job.");
        Stage = stage;
    }

    public void Finish(ProcessingFailure? failure, string[] warnings, int? count, DateTime now)
    {
        if (Status != ProcessingJobState.Processing && !(Status == ProcessingJobState.Queued && failure.HasValue))
            throw new InvalidOperationException("Job cannot be completed in its current state.");
        Stage = null; Failure = failure; Warnings = failure.HasValue ? [] : warnings; IndexedFragments = failure.HasValue ? null : count;
        Status = failure.HasValue ? ProcessingJobState.Failed : warnings.Length == 0 ? ProcessingJobState.Succeeded : ProcessingJobState.SucceededWithWarnings;
        FinishedAtUtc = now;
    }
}
