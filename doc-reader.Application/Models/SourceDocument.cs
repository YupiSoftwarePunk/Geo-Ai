namespace doc_reader.Application.Models;

public sealed record SourceDocument(string Source, string Text, Guid? DocumentId = null,
    string? ContentHash = null, long AccessVersion = 0, Guid? RequestedByUserId = null,
    IReadOnlyList<SourceFragment>? Fragments = null, string? ExtractionKey = null, DateTime? ModifiedAtUtc = null,
    bool RequireExtractionKey = false);
