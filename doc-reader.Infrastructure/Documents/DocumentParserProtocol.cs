using System.Text.Json;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Documents;

public static class DocumentParserProtocol
{
    public const string Route = "/extract";
    public const string OptionsHeader = "X-Document-Parser-Options";
    public const string FormatHeader = "X-Document-Parser-Format";

    public static bool RequiresIsolation(string extension) => extension is ".pdf" or ".docx" or ".xlsx" or ".pptx";

    internal static string EncodeOptions(DocumentExtractionOptions options) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(options with { Parser = null, RequireIsolatedPdfAndOffice = false }));

    public static DocumentExtractionOptions DecodeOptions(string encoded)
    {
        var options = JsonSerializer.Deserialize<DocumentExtractionOptions>(Convert.FromBase64String(encoded)) ?? throw new JsonException();
        return options with { Parser = null, RequireIsolatedPdfAndOffice = false };
    }

    public static async Task<byte[]?> EncodeResultAsync(DocumentExtractionResult result, int maxBytes, CancellationToken token)
    {
        using var buffer = new ResultBuffer(maxBytes);
        try
        {
            await JsonSerializer.SerializeAsync(buffer, result, cancellationToken: token);
            return buffer.ToArray();
        }
        catch (ExtractionLimitExceededException) { return null; }
    }

    internal static DocumentExtractionResult DecodeResult(ExtractionSource source, ReadOnlySpan<byte> bytes)
    {
        var wire = JsonSerializer.Deserialize<Result>(bytes) ?? throw new JsonException();
        if (wire.Segments is null || wire.Warnings is null || wire.Errors is null ||
            wire.Segments.Any(segment => segment is null || segment.SectionPath is null) ||
            wire.Errors.Length > 0 && (wire.Segments.Length > 0 || wire.Spreadsheet is not null)) throw new JsonException();
        if (wire.Spreadsheet is { } sheet && (sheet.Tables is null || sheet.Diagnostics is null ||
            sheet.Tables.Any(table => table is null || table.Rows is null || table.Columns is null ||
                table.Rows.Any(row => row is null || row.Cells is null)))) throw new JsonException();
        var spreadsheet = wire.Spreadsheet is null ? null : new SpreadsheetExtractionResult(source, wire.Spreadsheet.ExtractorVersion,
            wire.Spreadsheet.Tables.Select(table => new ExtractedSpreadsheetTable(table.Id, table.SheetName,
                table.Rows.Select(row => new SpreadsheetRow(row.Number, row.Cells)), table.Columns, table.Delimiter)),
            wire.Spreadsheet.Diagnostics);
        return new(source, wire.ExtractorVersion, wire.Segments.Select(segment => new ExtractionSegment(segment.Ordinal, segment.Text,
            segment.Kind, segment.Page, segment.SectionPath, segment.HeadingLevel, segment.Table)), wire.Warnings, wire.Errors, spreadsheet);
    }

    private sealed record Result(string ExtractorVersion, Segment[] Segments, ExtractionWarning[] Warnings,
        ExtractionError[] Errors, Spreadsheet? Spreadsheet);
    private sealed record Segment(int Ordinal, string Text, ExtractionSegmentKind Kind, int? Page, string[] SectionPath,
        int? HeadingLevel, ExtractionTableLocation? Table);
    private sealed record Spreadsheet(string ExtractorVersion, Table[] Tables, SpreadsheetDiagnostic[] Diagnostics);
    private sealed record Table(string Id, string? SheetName, char? Delimiter, Row[] Rows, SpreadsheetColumn[] Columns);
    private sealed record Row(int Number, SpreadsheetCell[] Cells);

    private sealed class ResultBuffer(int maxBytes) : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length > maxBytes - Length) throw new ExtractionLimitExceededException();
            return base.WriteAsync(buffer, cancellationToken);
        }
    }
}
