namespace doc_reader.Application.DTO.Documents;

// Structured citations for a future message contract. Existing messages keep string[] sources.
public sealed record DocumentCitation(
    Guid DocumentId,
    string FileName,
    string? Version,
    DateTimeOffset? ModifiedAtUtc,
    int? PageNumber,
    string? Section);
