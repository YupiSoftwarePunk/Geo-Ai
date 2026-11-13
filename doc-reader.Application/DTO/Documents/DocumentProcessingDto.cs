using doc_reader.Application.DTO.Jobs;

namespace doc_reader.Application.DTO.Documents;

public sealed record DocumentProcessingAttemptResponse(ProcessingJobResponse Job, string InputContentHash,
    string? OutputContentHash, string? OutputExtractionKey);
public sealed record DocumentProcessingStatusResponse(Guid DocumentId, bool IsEnabled, string CurrentContentHash,
    DocumentProcessingAttemptResponse? LastAttempt);
public sealed record DocumentFileVersionResponse(string ContentHash, long SizeBytes, DateTimeOffset CreatedAtUtc, bool IsCurrent);
