namespace doc_reader.Application.Models;

// Extracted coordinates belong to this document version; absence is not inferred as page 1.
public sealed record SourceFragment(string Text, int Ordinal, Guid? FragmentId = null, int? Page = null, string? Section = null,
    doc_reader.Domain.Entities.DocumentFragmentOrigin? Origin = null);
