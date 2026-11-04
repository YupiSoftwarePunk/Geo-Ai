namespace doc_reader.Application.DTO.Documents;

public sealed record DocumentFragmentReferenceResponse(Guid ChunkId, Guid? FragmentId, int Ordinal, int? Page,
    string? Section, string ContentHash, string? ExtractionKey, DateTime? ModifiedAtUtc, bool IsTruncated);
