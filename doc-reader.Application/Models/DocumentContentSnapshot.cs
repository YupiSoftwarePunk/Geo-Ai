using doc_reader.Domain.Entities;

namespace doc_reader.Application.Models;

public sealed record DocumentFragmentSnapshot(string Text, int? Page = null, string? Section = null, DocumentFragmentOrigin? Origin = null);

public sealed record DocumentContentSnapshot(string Text, string ContentHash, string FileName, string MediaType,
    long SizeBytes, DateTime ModifiedAtUtc, string ExtractionKey, IReadOnlyList<DocumentFragmentSnapshot> Fragments,
    DocumentExtractionMetadata? Extraction = null, string? SpreadsheetData = null)
{
    // The original bytes are kept only for persistence and never serialized in API responses.
    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? OriginalBytes { get; init; }

    public void ApplyTo(Document document)
    {
        document.ContentHash = ContentHash; document.FileName = FileName; document.MediaType = MediaType;
        document.SizeBytes = SizeBytes; document.ModifiedAtUtc = ModifiedAtUtc; document.ExtractionKey = ExtractionKey;
        document.Extraction = Extraction;
        document.SpreadsheetData = SpreadsheetData;
        document.OriginalBytes = OriginalBytes;
        document.Fragments = Fragments.Select((fragment, ordinal) => new DocumentFragment
        {
            Id = DocumentFragment.CreateId(document.Id, ExtractionKey, ordinal),
            DocumentId = document.Id,
            Ordinal = ordinal,
            Text = fragment.Text,
            Page = fragment.Page,
            Section = fragment.Section,
            Origin = fragment.Origin,
            ContentHash = ContentHash,
            ExtractionKey = ExtractionKey
        }).ToList();
    }
}
