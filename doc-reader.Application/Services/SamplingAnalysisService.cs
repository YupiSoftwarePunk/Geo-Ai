using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;

namespace doc_reader.Application.Services;

// The caller supplies its authenticated identity. This service checks document ACL
// and snapshot version before and after analysis; it does not authorize an agent.
public sealed class SamplingAnalysisService(IDocumentCatalogStore store, int? maximumRows = null, int? maximumSnapshotCharacters = null)
{
    public async Task<SamplingAnalysisResult> AnalyzeAsync(Guid userId, SamplingAnalysisRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (maximumRows is null or <= 0 || maximumSnapshotCharacters is null or <= 0) throw new FeatureNotConfiguredException();
        if (request.MaxRows <= 0 || request.MaxRows > maximumRows) throw new ArgumentException("Sampling analysis row limit exceeded.");
        if (userId == Guid.Empty || request.DocumentId == Guid.Empty) throw new ResourceAccessDeniedException();
        var document = await store.ReadSamplingSnapshotAsync(userId, request.DocumentId, maximumSnapshotCharacters.Value, token)
            ?? throw new ResourceAccessDeniedException();
        if (document.SpreadsheetData is null || !string.Equals(document.ContentHash, request.ContentHash, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Spreadsheet snapshot is unavailable or has changed.");
        var scope = new SourceDocument(document.RelativePath, "", document.Id, document.ContentHash,
            document.AccessVersion, userId, ExtractionKey: document.ExtractionKey, RequireExtractionKey: true);
        await store.ValidateAsync(userId, [scope], token);
        token.ThrowIfCancellationRequested();
        RawSnapshot raw;
        try { raw = JsonSerializer.Deserialize<RawSnapshot>(document.SpreadsheetData) ?? throw new JsonException(); }
        catch (JsonException) { throw new ArgumentException("Invalid spreadsheet snapshot."); }
        if (raw.Source is null || raw.Tables is null || raw.Diagnostics is null || raw.ExtractorVersion is null ||
            raw.Tables.Any(table => table is null || table.Rows is null || table.Columns is null || table.Rows.Any(row => row is null || row.Cells is null)))
            throw new ArgumentException("Invalid spreadsheet snapshot.");
        var tables = raw.Tables.Select(table => new ExtractedSpreadsheetTable(table.Id, table.SheetName,
            table.Rows.Select(row => new SpreadsheetRow(row.Number, row.Cells)), table.Columns, table.Delimiter)).ToArray();
        var snapshot = new SpreadsheetExtractionResult(raw.Source, raw.ExtractorVersion, tables, raw.Diagnostics);
        var result = new SamplingTableAnalyzer().Analyze(snapshot, request) with { ExtractionKey = document.ExtractionKey };
        await store.ValidateAsync(userId, [scope], token);
        return result;
    }

    private sealed record RawSnapshot(ExtractionSource Source, string ExtractorVersion, RawTable[] Tables, SpreadsheetDiagnostic[] Diagnostics);
    private sealed record RawTable(string Id, string? SheetName, char? Delimiter, RawRow[] Rows, SpreadsheetColumn[] Columns);
    private sealed record RawRow(int Number, SpreadsheetCell[] Cells);
}
