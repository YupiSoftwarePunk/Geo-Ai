namespace doc_reader.Application.Models;

public sealed record ProcessingJobClaim(Guid JobId, Guid Token, Guid DocumentId, string ContentHash, string? ExtractionKey, DateTime? DeadlineAtUtc = null);
