using doc_reader.Application.Contracts;
using doc_reader.Application.Models;

namespace doc_reader.Infrastructure.Documents;

// Adapts a structured, bounded spreadsheet parser to the existing text extraction contract.
// Raw formulas and cached formula values are deliberately excluded from indexed text.
public sealed class SpreadsheetDocumentExtractor(ISpreadsheetExtractor spreadsheet) : IDocumentTextExtractor
{
    private readonly ISpreadsheetExtractor spreadsheet = spreadsheet ?? throw new ArgumentNullException(nameof(spreadsheet));
    public string Version => "spreadsheet-segments-v1:" + spreadsheet.Version;
    public bool Supports(string extension) => spreadsheet.Supports(extension);

    public async Task<DocumentExtractionResult> ExtractAsync(ExtractionSource source, ReadOnlyMemory<byte> content, CancellationToken token)
    {
        var result = await spreadsheet.ExtractAsync(source, content, token);
        token.ThrowIfCancellationRequested();
        if (result.HasErrors)
        {
            var error = result.Diagnostics.First(item => item.Severity == SpreadsheetDiagnosticSeverity.Error).Code switch
            {
                SpreadsheetDiagnosticCode.InvalidEncoding => ExtractionErrorCode.InvalidEncoding,
                SpreadsheetDiagnosticCode.LimitExceeded => ExtractionErrorCode.LimitExceeded,
                SpreadsheetDiagnosticCode.UnsupportedFeature => ExtractionErrorCode.UnsupportedFormat,
                _ => ExtractionErrorCode.CorruptFile
            };
            return new(source, Version, [], errors: [new(error)]);
        }
        var segments = new List<ExtractionSegment>();
        foreach (var table in result.Tables)
            foreach (var row in table.Rows)
                foreach (var cell in row.Cells)
                {
                    token.ThrowIfCancellationRequested();
                    if (cell.Presence != SpreadsheetCellPresence.Present || cell.Formula is not null ||
                        cell.Kind is SpreadsheetValueKind.Blank or SpreadsheetValueKind.Error or SpreadsheetValueKind.Unknown ||
                        string.IsNullOrWhiteSpace(cell.RawValue)) continue;
                    var location = new ExtractionTableLocation(table.Id, table.SheetName, row.Number, row.Number, cell.Column, cell.Column);
                    segments.Add(new ExtractionSegment(segments.Count, cell.RawValue, ExtractionSegmentKind.Table, table: location));
                }
        var warnings = result.Diagnostics.Where(item => item.Severity == SpreadsheetDiagnosticSeverity.Warning)
            .Select(item => item.Code == SpreadsheetDiagnosticCode.LegacyEncodingUsed
                ? new ExtractionWarning(ExtractionWarningCode.LegacyEncodingUsed)
                : new ExtractionWarning(ExtractionWarningCode.UnsupportedElement)).Distinct().ToArray();
        return new(source, Version, segments, warnings);
    }
}
