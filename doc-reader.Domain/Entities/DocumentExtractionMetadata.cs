namespace doc_reader.Domain.Entities;

// Persist stable code names, not parser exceptions or enum ordinals. Unknown legacy metadata is null.
public sealed record DocumentExtractionDiagnostic(string Code, int? SegmentOrdinal, int? Page = null);
public sealed record DocumentExtractionMetadata(string ExtractorVersion, string Outcome,
    DocumentExtractionDiagnostic[] Warnings, DocumentExtractionDiagnostic[] Errors);
public sealed record DocumentTableLocation(string TableId, string? Sheet, int? StartRow, int? EndRow, int? StartColumn, int? EndColumn);
public sealed record DocumentFragmentOrigin(int SegmentOrdinal, string Kind, string[] SectionPath,
    int? HeadingLevel, DocumentTableLocation? Table);
