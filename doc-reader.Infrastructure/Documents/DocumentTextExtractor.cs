using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Documents;

// Selection and a common result for every currently supported format. No storage access.
public sealed class DocumentTextExtractor : IDocumentTextExtractor, IDisposable
{
    private readonly TextDocumentExtractor text;
    private readonly DocumentExtractionOptions options;
    private readonly IReadOnlyList<ISpreadsheetExtractor> spreadsheets;
    private readonly DocumentParserClient? parser;
    public string Version => "document-v2:" + text.Version;

    public DocumentTextExtractor(DocumentExtractionOptions? options = null, IEnumerable<ISpreadsheetExtractor>? spreadsheets = null)
    {
        this.options = options ?? new();
        if (this.options.MaxCharacters is <= 0 || this.options.MaxSegments is <= 0 || this.options.MaxArchiveEntries is <= 0 ||
            this.options.MaxArchiveUncompressedBytes is <= 0 || this.options.MaxArchiveXmlDepth is <= 0 || this.options.MaxPdfStackDepth is <= 0 ||
            this.options.MaxArchivePartBytes is <= 0 || this.options.MaxArchiveXmlElements is <= 0 ||
            this.options.MaxArchiveXmlCharacters is <= 0 || this.options.MaxPdfPages is <= 0 || this.options.MaxRtfDepth is <= 0 ||
            this.options.MaxFragments is <= 0 || this.options.MaxSpreadsheetSnapshotBytes is <= 0 ||
            this.options.MaxArchiveEntries.HasValue != this.options.MaxArchiveUncompressedBytes.HasValue ||
            this.options.MaxArchiveEntries.HasValue != this.options.MaxArchiveXmlDepth.HasValue)
            throw new ArgumentException("Extraction limits must be positive when configured.");
        text = new(this.options.TextEncoding, this.options.MaxCharacters);
        this.spreadsheets = (spreadsheets ?? ConfiguredSpreadsheets(this.options)).ToArray();
        if (this.spreadsheets.Any(item => item is null)) throw new ArgumentException("Invalid spreadsheet extractor.", nameof(spreadsheets));
        if (this.options.RequireIsolatedPdfAndOffice && this.options.Parser is not null && OperatingSystem.IsLinux())
            parser = new(this.options.Parser);
    }

    private static IEnumerable<ISpreadsheetExtractor> ConfiguredSpreadsheets(DocumentExtractionOptions options)
    {
        if (options.Csv is not null) yield return new CsvSpreadsheetExtractor(options.Csv);
        if (options.Xlsx is not null) yield return new XlsxSpreadsheetExtractor(options.Xlsx);
    }

    public bool Supports(string extension) => DocumentLoader.GetSupportedExtensions().Contains(extension, StringComparer.OrdinalIgnoreCase);

    public async Task<DocumentExtractionResult> ExtractAsync(ExtractionSource source, ReadOnlyMemory<byte> content, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(source.FileName).ToLowerInvariant();
        DocumentExtractionResult result;
        if (!Supports(extension)) return new(source, Version, [], errors: [new(ExtractionErrorCode.UnsupportedFormat)]);
        if (options.RequireIsolatedPdfAndOffice && DocumentParserProtocol.RequiresIsolation(extension))
            return parser is null ? new(source, Version, [], errors: [new(ExtractionErrorCode.ConfigurationMissing)]) :
                await parser.ExtractAsync(source, extension, content, options, Version, token);
        if (extension is ".docx" or ".xlsx" or ".pptx")
        {
            if (!options.MaxArchiveEntries.HasValue)
                return new(source, Version, [], errors: [new(ExtractionErrorCode.ConfigurationMissing)]);
            try
            {
                if (!await DocumentArchiveGuard.WithinLimitsAsync(content, options.MaxArchiveEntries.Value,
                        options.MaxArchiveUncompressedBytes!.Value, options.MaxArchiveXmlDepth!.Value, token,
                        options.MaxArchivePartBytes, options.MaxArchiveXmlElements, options.MaxArchiveXmlCharacters))
                    return new(source, Version, [], errors: [new(ExtractionErrorCode.LimitExceeded)]);
            }
            catch (Exception error) when (error is InvalidDataException or System.Xml.XmlException or IOException)
            { return new(source, Version, [], errors: [new(ExtractionErrorCode.CorruptFile)]); }
        }
        var matching = spreadsheets.Where(item => item.Supports(extension)).ToArray();
        if (matching.Length > 1) throw new InvalidOperationException("Ambiguous spreadsheet extractor configuration.");
        // The legacy XLSX reader materializes a workbook without row, column,
        // sheet or cell bounds. Archive limits do not bound that object graph.
        if (extension == ".xlsx" && matching.Length == 0)
            return new(source, Version, [], errors: [new(ExtractionErrorCode.ConfigurationMissing)]);
        if (matching.Length == 1)
        {
            try { result = await new SpreadsheetDocumentExtractor(matching[0], options.MaxCharacters, options.MaxSegments).ExtractAsync(source, content, token); }
            catch (ExtractionLimitExceededException) { return new(source, Version, [], errors: [new(ExtractionErrorCode.LimitExceeded)]); }
        }
        else if (text.Supports(extension)) result = await text.ExtractAsync(source, content, token);
        else if (extension == ".pdf")
        {
            try { result = PdfDocumentExtractor.Extract(source, content, token, options.MaxCharacters, options.MaxSegments, options.MaxPdfStackDepth, options.MaxPdfPages); }
            catch (ExtractionLimitExceededException) { return new(source, PdfDocumentExtractor.Version, [], errors: [new(ExtractionErrorCode.LimitExceeded)]); }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            { return new(source, PdfDocumentExtractor.Version, [], errors: [new(ExtractionErrorCode.CorruptFile)]); }
        }
        else if (extension == ".docx")
        {
            try { result = WordDocumentExtractor.Extract(source, content, token, ArchivePartLimit(), options.MaxCharacters, options.MaxSegments); }
            catch (ExtractionLimitExceededException) { return new(source, WordDocumentExtractor.Version, [], errors: [new(ExtractionErrorCode.LimitExceeded)]); }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            { return new(source, WordDocumentExtractor.Version, [], errors: [new(ExtractionErrorCode.CorruptFile)]); }
        }
        else if (extension is not (".pdf" or ".docx" or ".xlsx" or ".pptx" or ".rtf"))
            result = await text.ExtractTextAsync(source, content, token);
        else
        {
            try
            {
                var sections = DocumentLoader.ExtractSections(content.ToArray(), extension, token, ArchivePartLimit(), options.MaxCharacters, options.MaxRtfDepth);
                var segments = sections.Where(s => !string.IsNullOrWhiteSpace(s.Text)).Select((section, ordinal) =>
                    new ExtractionSegment(ordinal, section.Text.ReplaceLineEndings("\n"), page: section.Page,
                        sectionPath: section.Section is null ? [] : [section.Section])).ToArray();
                result = new(source, "legacy-formats-v1", segments,
                    segments.Length > 0 && extension is ".xlsx" or ".pptx" or ".csv" or ".tsv"
                        ? [new(ExtractionWarningCode.MissingLocationMetadata)] : []);
            }
            catch (ExtractionLimitExceededException) { return new(source, Version, [], errors: [new(ExtractionErrorCode.LimitExceeded)]); }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            {
                return new(source, Version, [], errors: [new(ExtractionErrorCode.CorruptFile)]);
            }
        }
        token.ThrowIfCancellationRequested();
        if (options.MaxSegments.HasValue && result.Segments.Count > options.MaxSegments.Value ||
            options.MaxCharacters.HasValue && result.Segments.Sum(s => (long)s.Text.Length) > options.MaxCharacters.Value)
            return new(source, Version, [], errors: [new(ExtractionErrorCode.LimitExceeded)]);
        return result;
    }

    private long ArchivePartLimit() => options.MaxArchiveXmlCharacters ?? options.MaxArchivePartBytes ?? options.MaxArchiveUncompressedBytes ?? 0;

    public void Dispose() => parser?.Dispose();
}
