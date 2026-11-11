using doc_reader.Application.Contracts;
using doc_reader.Application.Models;

namespace doc_reader.Infrastructure.Documents;

// Adapts a structured, bounded spreadsheet parser to the existing text extraction contract.
// Raw formulas and cached formula values are deliberately excluded from indexed text.
public sealed class SpreadsheetDocumentExtractor(ISpreadsheetExtractor spreadsheet) : IDocumentTextExtractor
{
    private readonly ISpreadsheetExtractor spreadsheet = spreadsheet ?? throw new ArgumentNullException(nameof(spreadsheet));
    public string Version => "spreadsheet-segments-v4:" + spreadsheet.Version;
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
        {
            var headerRowNumbers = table.Columns.Where(column => column.HeaderRow.HasValue).Select(column => column.HeaderRow!.Value).ToHashSet();
            var headerCells = table.Rows.Where(row => headerRowNumbers.Contains(row.Number))
                .SelectMany(row => row.Cells.Select(cell => (row.Number, Cell: cell)))
                .ToDictionary(item => (item.Number, item.Cell.Column), item => item.Cell);
            var candidates = table.Columns.Where(column => column.HeaderRow.HasValue && headerCells.ContainsKey((column.HeaderRow.Value, column.Number)))
                .Select(column => (Column: column, Cell: headerCells[(column.HeaderRow!.Value, column.Number)]))
                .Where(item => item.Cell.Kind == SpreadsheetValueKind.Text && item.Cell.Formula is null && !string.IsNullOrWhiteSpace(item.Cell.RawValue))
                .Select(item => (item.Column.Number, Row: item.Column.HeaderRow!.Value, Text: item.Cell.RawValue!.Trim())).ToArray();
            var duplicateNames = candidates.GroupBy(item => item.Text, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var headers = candidates.Where(item => !duplicateNames.Contains(item.Text)).ToDictionary(item => item.Number);
            foreach (var row in table.Rows)
            {
                var rowCells = new List<SpreadsheetCell>();
                foreach (var cell in row.Cells)
                {
                    token.ThrowIfCancellationRequested();
                    if (cell.Presence != SpreadsheetCellPresence.Present || cell.Formula is not null ||
                        cell.Kind is SpreadsheetValueKind.Blank or SpreadsheetValueKind.Error or SpreadsheetValueKind.Unknown ||
                        string.IsNullOrWhiteSpace(cell.RawValue)) continue;
                    var location = new ExtractionTableLocation(table.Id, table.SheetName, row.Number, row.Number, cell.Column, cell.Column);
                    segments.Add(new ExtractionSegment(segments.Count, cell.RawValue, ExtractionSegmentKind.Table, table: location));
                    rowCells.Add(cell);
                }
                // A row-level segment preserves relationships between values for retrieval.
                if (rowCells.Count > 1 && row.Cells.All(cell => cell.Formula is null && cell.Kind is not (SpreadsheetValueKind.Unknown or SpreadsheetValueKind.Error)))
                {
                    // CSV fields retain their separator and blanks; sparse XLSX columns are labelled explicitly.
                    var headerRows = new List<int>();
                    string FormatCell(SpreadsheetCell cell)
                    {
                        if (headers.TryGetValue(cell.Column, out var header) && header.Row != row.Number)
                        {
                            headerRows.Add(header.Row);
                            return $"{header.Text}: {cell.RawValue}";
                        }
                        return $"столбец {cell.Column}: {cell.RawValue}";
                    }
                    var text = table.Delimiter is char delimiter
                        ? string.Join(delimiter, row.Cells.Select(cell => CsvField(cell, delimiter)))
                        : string.Join("\t", rowCells.Select(FormatCell));
                    var location = new ExtractionTableLocation(table.Id, table.SheetName,
                        headerRows.Count == 0 ? row.Number : Math.Min(row.Number, headerRows.Min()),
                        headerRows.Count == 0 ? row.Number : Math.Max(row.Number, headerRows.Max()), rowCells[0].Column, rowCells[^1].Column);
                    segments.Add(new ExtractionSegment(segments.Count, text, ExtractionSegmentKind.Table, table: location));
                }
            }
        }
        var warnings = result.Diagnostics.Where(item => item.Severity == SpreadsheetDiagnosticSeverity.Warning)
            .Select(item => item.Code == SpreadsheetDiagnosticCode.LegacyEncodingUsed
                ? new ExtractionWarning(ExtractionWarningCode.LegacyEncodingUsed)
                : new ExtractionWarning(ExtractionWarningCode.UnsupportedElement)).Distinct().ToArray();
        return new(source, Version, segments, warnings, spreadsheet: result);
    }

    private static string CsvField(SpreadsheetCell cell, char delimiter)
    {
        var text = cell.RawValue ?? "";
        return text.IndexOfAny([delimiter, '"', '\r', '\n']) >= 0 || text.Length == 0 && cell.Kind == SpreadsheetValueKind.Text
            ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}
