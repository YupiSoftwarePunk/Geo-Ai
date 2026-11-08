using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Documents;

// Selection and a common result for every currently supported format. No storage access.
public sealed class DocumentTextExtractor : IDocumentTextExtractor
{
    private readonly TextDocumentExtractor text;
    private readonly DocumentExtractionOptions options;
    private readonly IReadOnlyList<ISpreadsheetExtractor> spreadsheets;
    public string Version => "document-v2:" + text.Version;

    public DocumentTextExtractor(DocumentExtractionOptions? options = null, IEnumerable<ISpreadsheetExtractor>? spreadsheets = null)
    {
        this.options = options ?? new();
        if (this.options.MaxCharacters is <= 0 || this.options.MaxSegments is <= 0)
            throw new ArgumentException("Extraction limits must be positive when configured.");
        text = new(this.options.TextEncoding);
        this.spreadsheets = (spreadsheets ?? ConfiguredSpreadsheets(this.options)).ToArray();
        if (this.spreadsheets.Any(item => item is null)) throw new ArgumentException("Invalid spreadsheet extractor.", nameof(spreadsheets));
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
        var matching = spreadsheets.Where(item => item.Supports(extension)).ToArray();
        if (matching.Length > 1) throw new InvalidOperationException("Ambiguous spreadsheet extractor configuration.");
        if (matching.Length == 1) result = await new SpreadsheetDocumentExtractor(matching[0]).ExtractAsync(source, content, token);
        else if (text.Supports(extension)) result = await text.ExtractAsync(source, content, token);
        else if (extension == ".pdf")
        {
            try { result = PdfDocumentExtractor.Extract(source, content, token); }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            { return new(source, PdfDocumentExtractor.Version, [], errors: [new(ExtractionErrorCode.CorruptFile)]); }
        }
        else if (extension == ".docx")
        {
            try { result = WordDocumentExtractor.Extract(source, content, token); }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            { return new(source, WordDocumentExtractor.Version, [], errors: [new(ExtractionErrorCode.CorruptFile)]); }
        }
        else if (extension is not (".pdf" or ".docx" or ".xlsx" or ".pptx" or ".rtf"))
            result = await text.ExtractTextAsync(source, content, token);
        else
        {
            try
            {
                var sections = DocumentLoader.ExtractSections(content.ToArray(), extension, token);
                var segments = sections.Where(s => !string.IsNullOrWhiteSpace(s.Text)).Select((section, ordinal) =>
                    new ExtractionSegment(ordinal, section.Text.ReplaceLineEndings("\n"), page: section.Page,
                        sectionPath: section.Section is null ? [] : [section.Section])).ToArray();
                result = new(source, "legacy-formats-v1", segments,
                    segments.Length > 0 && extension is ".xlsx" or ".pptx" or ".csv" or ".tsv"
                        ? [new(ExtractionWarningCode.MissingLocationMetadata)] : []);
            }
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
}
