namespace doc_reader.Domain.Entities;

// Evidence passed to generation, not an assertion that the model cited it correctly.
public sealed record DocumentFragmentReference(Guid DocumentId, Guid ChunkId, Guid? FragmentId, int Ordinal,
    int? Page, string? Section, string ContentHash, string? ExtractionKey, DateTime? ModifiedAtUtc, bool IsTruncated = false);
