using System.Globalization;
using System.Text;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;

namespace doc_reader.Infrastructure.Documents;

// Limits are supplied by the caller; no file size or workload policy is inferred here.
public sealed record CsvExtractionOptions
{
    public required int MaxBytes { get; init; }
    public required int MaxRows { get; init; }
    public required int MaxColumns { get; init; }
    public required int MaxCells { get; init; }
    public char? Delimiter { get; init; }
    public int? HeaderRow { get; init; }
    public TextFileEncoding Encoding { get; init; } = TextFileEncoding.Utf8;
}

public sealed class CsvSpreadsheetExtractor : ISpreadsheetExtractor
{
    private const string TableId = "csv-1";
    private static readonly char[] Delimiters = [',', ';', '\t'];
    private readonly CsvExtractionOptions options;
    private readonly TextDocumentExtractor decoder;

    public CsvSpreadsheetExtractor(CsvExtractionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxBytes <= 0 || options.MaxRows <= 0 || options.MaxColumns <= 0 || options.MaxCells <= 0 ||
            options.HeaderRow is <= 0 || options.Delimiter.HasValue && !Delimiters.Contains(options.Delimiter.Value) ||
            !Enum.IsDefined(options.Encoding)) throw new ArgumentException("Invalid CSV extraction options.", nameof(options));
        this.options = options;
        decoder = new TextDocumentExtractor(options.Encoding);
    }

    public string Version => $"csv-v1:{options.Encoding}:{(options.Delimiter.HasValue ? ((int)options.Delimiter.Value).ToString(CultureInfo.InvariantCulture) : "auto")}:{options.HeaderRow?.ToString(CultureInfo.InvariantCulture) ?? "no-header"}";
    public bool Supports(string extension) => string.Equals(extension, ".csv", StringComparison.OrdinalIgnoreCase);

    public Task<SpreadsheetExtractionResult> ExtractAsync(ExtractionSource source, ReadOnlyMemory<byte> content, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (!Supports(Path.GetExtension(source.FileName))) return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.UnsupportedFeature));
        if (content.Length > options.MaxBytes) return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.LimitExceeded));
        string text;
        bool legacy;
        try { text = decoder.Decode(content.Span, out legacy); }
        catch (DecoderFallbackException) { return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.InvalidEncoding)); }
        if (text.Contains('\0') || string.IsNullOrWhiteSpace(text)) return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.InvalidStructure));

        List<List<Field>> rows;
        char selectedDelimiter;
        if (options.Delimiter is char delimiter)
        {
            selectedDelimiter = delimiter;
            var status = Parse(text, delimiter, token, out rows);
            if (status is not null) return Task.FromResult(Failure(source, status.Value));
        }
        else
        {
            var candidates = new List<(char Delimiter, List<List<Field>> Rows)>();
            var limitHit = false;
            foreach (var candidate in Delimiters)
            {
                var status = Parse(text, candidate, token, out var parsed);
                limitHit |= status == SpreadsheetDiagnosticCode.LimitExceeded;
                if (status is null && parsed.Count > 0 && parsed[0].Count > 1 && parsed.All(row => row.Count == parsed[0].Count))
                    candidates.Add((candidate, parsed));
            }
            if (limitHit) return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.LimitExceeded));
            if (candidates.Count != 1) return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.AmbiguousDelimiter));
            selectedDelimiter = candidates[0].Delimiter;
            rows = candidates[0].Rows;
        }

        if (rows.Count == 0 || options.HeaderRow > rows.Count) return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.InvalidStructure));
        var diagnostics = new List<SpreadsheetDiagnostic>();
        if (legacy) diagnostics.Add(new(SpreadsheetDiagnosticCode.LegacyEncodingUsed, SpreadsheetDiagnosticSeverity.Warning));
        var tableRows = rows.Select((row, index) => new SpreadsheetRow(index + 1,
            row.Select((field, column) => new SpreadsheetCell(column + 1, SpreadsheetCellPresence.Present,
                field.Value.Length == 0 && !field.Quoted ? SpreadsheetValueKind.Blank : SpreadsheetValueKind.Text, field.Value)))).ToArray();
        var width = rows.Max(row => row.Count);
        foreach (var row in tableRows.Where(row => row.Cells.Count != width))
            diagnostics.Add(new(SpreadsheetDiagnosticCode.InvalidStructure, SpreadsheetDiagnosticSeverity.Warning, TableId, row.Number));
        var columns = new List<SpreadsheetColumn>();
        if (options.HeaderRow is int headerNumber)
        {
            var header = tableRows[headerNumber - 1];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in header.Cells)
            {
                columns.Add(new SpreadsheetColumn(cell.Column, headerNumber));
                var name = cell.RawValue?.Trim();
                if (string.IsNullOrEmpty(name) || !seen.Add(name))
                    diagnostics.Add(new(SpreadsheetDiagnosticCode.AmbiguousHeader, SpreadsheetDiagnosticSeverity.Warning, TableId, headerNumber, cell.Column));
            }
        }
        var table = new ExtractedSpreadsheetTable(TableId, null, tableRows, columns, selectedDelimiter);
        return Task.FromResult(new SpreadsheetExtractionResult(source, Version, [table], diagnostics));
    }

    private SpreadsheetExtractionResult Failure(ExtractionSource source, SpreadsheetDiagnosticCode code) =>
        new(source, Version, [], [new(code, SpreadsheetDiagnosticSeverity.Error)]);

    private sealed record Field(string Value, bool Quoted);

    private SpreadsheetDiagnosticCode? Parse(string text, char delimiter, CancellationToken token, out List<List<Field>> rows)
    {
        rows = [];
        var row = new List<Field>();
        var value = new StringBuilder();
        var inQuotes = false; var quoted = false; var closed = false; var fieldStarted = false; var cells = 0;
        SpreadsheetDiagnosticCode? AddField()
        {
            if (row.Count >= options.MaxColumns || cells >= options.MaxCells) return SpreadsheetDiagnosticCode.LimitExceeded;
            row.Add(new Field(value.ToString(), quoted)); cells++;
            value.Clear(); quoted = false; closed = false; fieldStarted = false;
            return null;
        }
        for (var i = 0; i < text.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { value.Append('"'); i++; }
                    else { inQuotes = false; closed = true; }
                }
                else value.Append(ch);
                continue;
            }
            if (ch == delimiter || ch is '\r' or '\n')
            {
                var error = AddField();
                if (error is not null) return error;
                if (ch == delimiter) continue;
                if (rows.Count >= options.MaxRows) return SpreadsheetDiagnosticCode.LimitExceeded;
                rows.Add(row); row = [];
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                continue;
            }
            if (closed) return SpreadsheetDiagnosticCode.InvalidStructure;
            if (ch == '"')
            {
                if (fieldStarted) return SpreadsheetDiagnosticCode.InvalidStructure;
                quoted = true; inQuotes = true; fieldStarted = true;
            }
            else { value.Append(ch); fieldStarted = true; }
        }
        if (inQuotes) return SpreadsheetDiagnosticCode.InvalidStructure;
        if (row.Count > 0 || fieldStarted || closed)
        {
            var error = AddField();
            if (error is not null) return error;
            if (rows.Count >= options.MaxRows) return SpreadsheetDiagnosticCode.LimitExceeded;
            rows.Add(row);
        }
        return null;
    }
}
