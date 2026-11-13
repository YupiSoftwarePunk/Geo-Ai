using doc_reader.Domain.Entities;

namespace doc_reader.Application.Models;

// A job's input and published snapshot metadata, not a retained copy of the source file.
public sealed record DocumentProcessingAttempt(ProcessingJob Job, string InputContentHash,
    string? OutputContentHash, string? OutputExtractionKey);
