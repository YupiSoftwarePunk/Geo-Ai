namespace doc_reader.Application.Models;

public enum ExtractionOutcome { Succeeded, SucceededWithWarnings, Empty, Partial, Failed }
public enum ExtractionSegmentKind { Text, Heading, Table }
public enum ExtractionWarningCode { LegacyEncodingUsed, MissingLocationMetadata, UnsupportedElement, PossibleOcrRequired }
public enum ExtractionErrorCode { UnsupportedFormat, UnsupportedEncoding, InvalidEncoding, CorruptFile, LimitExceeded, ExtractionFailed, ConfigurationMissing }

// Application contract, not an HTTP response: source IDs are assigned by the server.
public sealed record ExtractionSource
{
    public string Id { get; }
    public string FileName { get; }
    public string MediaType { get; }
    public string ContentHash { get; }

    public ExtractionSource(string id, string fileName, string mediaType, string contentHash)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".." ||
            fileName.IndexOfAny(['/', '\\', ':']) >= 0 || fileName.Any(char.IsControl) || string.IsNullOrWhiteSpace(mediaType) ||
            contentHash is null || contentHash.Length != 64 || contentHash.Any(c => !char.IsAsciiHexDigit(c)))
            throw new ArgumentException("Invalid extraction source metadata.");
        Id = id; FileName = fileName; MediaType = mediaType; ContentHash = contentHash.ToLowerInvariant();
    }
}

// Coordinates are one-based when present; no format-specific bounds are guessed here.
public sealed record ExtractionTableLocation
{
    public string TableId { get; }
    public string? Sheet { get; }
    public int? StartRow { get; }
    public int? EndRow { get; }
    public int? StartColumn { get; }
    public int? EndColumn { get; }

    public ExtractionTableLocation(string tableId, string? sheet = null, int? startRow = null, int? endRow = null,
        int? startColumn = null, int? endColumn = null)
    {
        if (string.IsNullOrWhiteSpace(tableId) || sheet is not null && string.IsNullOrWhiteSpace(sheet) ||
            startRow is <= 0 || endRow is <= 0 || startColumn is <= 0 || endColumn is <= 0 ||
            endRow.HasValue && (!startRow.HasValue || endRow < startRow) ||
            endColumn.HasValue && (!startColumn.HasValue || endColumn < startColumn))
            throw new ArgumentException("Invalid extraction table coordinates.");
        TableId = tableId; Sheet = sheet; StartRow = startRow; EndRow = endRow; StartColumn = startColumn; EndColumn = endColumn;
    }
}

public sealed record ExtractionSegment
{
    public int Ordinal { get; }
    public string Text { get; }
    public ExtractionSegmentKind Kind { get; }
    public int? Page { get; }
    public IReadOnlyList<string> SectionPath { get; }
    public int? HeadingLevel { get; }
    public ExtractionTableLocation? Table { get; }

    public ExtractionSegment(int ordinal, string text, ExtractionSegmentKind kind = ExtractionSegmentKind.Text,
        int? page = null, IEnumerable<string>? sectionPath = null, int? headingLevel = null, ExtractionTableLocation? table = null)
    {
        var sections = sectionPath?.ToArray() ?? [];
        if (ordinal < 0 || string.IsNullOrWhiteSpace(text) || !Enum.IsDefined(kind) || page is <= 0 ||
            sections.Any(string.IsNullOrWhiteSpace) || headingLevel is <= 0 ||
            (kind == ExtractionSegmentKind.Heading) != headingLevel.HasValue ||
            (kind == ExtractionSegmentKind.Table) != (table is not null))
            throw new ArgumentException("Invalid extraction segment.");
        Ordinal = ordinal; Text = text; Kind = kind; Page = page; SectionPath = Array.AsReadOnly(sections);
        HeadingLevel = headingLevel; Table = table;
    }
}

public sealed record ExtractionWarning(ExtractionWarningCode Code, int? SegmentOrdinal = null, int? Page = null);
public sealed record ExtractionError(ExtractionErrorCode Code, int? SegmentOrdinal = null);

public sealed class DocumentExtractionResult
{
    public ExtractionSource Source { get; }
    public string ExtractorVersion { get; }
    public IReadOnlyList<ExtractionSegment> Segments { get; }
    public IReadOnlyList<ExtractionWarning> Warnings { get; }
    public IReadOnlyList<ExtractionError> Errors { get; }
    public ExtractionOutcome Outcome { get; }
    public bool CanIndex => Outcome is ExtractionOutcome.Succeeded or ExtractionOutcome.SucceededWithWarnings;
    public SpreadsheetExtractionResult? Spreadsheet { get; }

    public DocumentExtractionResult(ExtractionSource source, string extractorVersion, IEnumerable<ExtractionSegment> segments,
        IEnumerable<ExtractionWarning>? warnings = null, IEnumerable<ExtractionError>? errors = null, SpreadsheetExtractionResult? spreadsheet = null)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(segments);
        if (string.IsNullOrWhiteSpace(extractorVersion)) throw new ArgumentException("Extractor version is required.");
        var parts = segments.ToArray(); var warningList = warnings?.ToArray() ?? []; var errorList = errors?.ToArray() ?? [];
        if (parts.Where((part, index) => part is null || part.Ordinal != index).Any() ||
            warningList.Any(w => w is null || !Enum.IsDefined(w.Code) || w.SegmentOrdinal is < 0 || w.SegmentOrdinal >= parts.Length || w.Page is <= 0) ||
            errorList.Any(e => e is null || !Enum.IsDefined(e.Code) || e.SegmentOrdinal is < 0 || e.SegmentOrdinal >= parts.Length))
            throw new ArgumentException("Invalid extraction result metadata.");
        Source = source; ExtractorVersion = extractorVersion;
        if (spreadsheet is not null && (spreadsheet.Source != source || spreadsheet.HasErrors))
            throw new ArgumentException("Invalid structured spreadsheet source.");
        Spreadsheet = spreadsheet;
        Segments = Array.AsReadOnly(parts); Warnings = Array.AsReadOnly(warningList); Errors = Array.AsReadOnly(errorList);
        Outcome = errorList.Length > 0 ? parts.Length > 0 ? ExtractionOutcome.Partial : ExtractionOutcome.Failed
            : parts.Length == 0 ? ExtractionOutcome.Empty : warningList.Length > 0 ? ExtractionOutcome.SucceededWithWarnings : ExtractionOutcome.Succeeded;
    }
}
