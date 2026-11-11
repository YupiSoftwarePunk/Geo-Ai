using System.Text;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Documents;
using Xunit;

namespace doc_reader.Tests;

public sealed class SpreadsheetDocumentExtractorTests
{
    private static readonly ExtractionSource Source = new("doc", "пробы.csv", "text/csv", new string('a', 64));

    [Fact]
    public async Task CsvCellsBecomeIndividuallyLocatedSegments()
    {
        var parser = new CsvSpreadsheetExtractor(new CsvExtractionOptions
        {
            MaxBytes = 1000,
            MaxRows = 10,
            MaxColumns = 10,
            MaxCells = 100,
            Delimiter = ';',
            HeaderRow = 1
        });
        var extractor = new SpreadsheetDocumentExtractor(parser);
        var result = await extractor.ExtractAsync(Source, Encoding.UTF8.GetBytes("Проба;Пористость\nК-17;17,25"), CancellationToken.None);
        Assert.True(result.CanIndex);
        var cell = Assert.Single(result.Segments, segment => segment.Text == "17,25");
        Assert.Equal(ExtractionSegmentKind.Table, cell.Kind);
        Assert.Equal("csv-1", cell.Table!.TableId);
        Assert.Equal(2, cell.Table.StartRow);
        Assert.Equal(2, cell.Table.StartColumn);
        Assert.Contains(parser.Version, result.ExtractorVersion);
        var row = Assert.Single(result.Segments, segment => segment.Text == "К-17;17,25");
        Assert.Equal(2, row.Table!.StartRow);
        Assert.Equal(1, row.Table.StartColumn);
        Assert.Equal(2, row.Table.EndColumn);
    }

    [Fact]
    public async Task FormulasAndCachedValuesAreNeverIndexedAsText()
    {
        var formula = new SpreadsheetFormula("WEBSERVICE(\"private\")", true, SpreadsheetValueKind.Text, "secret-cache");
        var table = new ExtractedSpreadsheetTable("sheet-1", "Лист", [new(2, [
            new(1, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Unknown, formula: formula),
            new(2, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "подтверждённый текст")])]);
        var structured = new SpreadsheetExtractionResult(Source, "v1", [table],
            [new(SpreadsheetDiagnosticCode.FormulaNotEvaluated, SpreadsheetDiagnosticSeverity.Warning, "sheet-1", 2, 1)]);
        var result = await new SpreadsheetDocumentExtractor(new Stub(structured)).ExtractAsync(Source, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        var cell = Assert.Single(result.Segments);
        Assert.Equal("подтверждённый текст", cell.Text);
        Assert.Equal("Лист", cell.Table!.Sheet);
        Assert.Equal(2, cell.Table.StartColumn);
        Assert.Equal(ExtractionWarningCode.UnsupportedElement, Assert.Single(result.Warnings).Code);
    }

    [Fact]
    public async Task CsvRowContextPreservesBlankColumnsAndQuotesDelimiters()
    {
        var parser = new CsvSpreadsheetExtractor(new CsvExtractionOptions
        {
            MaxBytes = 1000,
            MaxRows = 10,
            MaxColumns = 10,
            MaxCells = 100,
            Delimiter = ';'
        });
        var result = await new SpreadsheetDocumentExtractor(parser).ExtractAsync(Source,
            Encoding.UTF8.GetBytes("\"К;17\";;\"\";2"), CancellationToken.None);
        Assert.Contains(result.Segments, segment => segment.Text == "\"К;17\";;\"\";2");
    }

    [Fact]
    public async Task XlsxRowContextPairsExplicitHeadersWithValuesAndCitesBothRows()
    {
        var table = new ExtractedSpreadsheetTable("sheet-1", "Лист", [
            new(1, [new(1, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "Проба"),
                new(3, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "Пористость, %")]),
            new(2, [new(1, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "ЛБ-09"),
                new(3, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Number, "17")])],
            [new(1, headerRow: 1), new(3, headerRow: 1)]);
        var structured = new SpreadsheetExtractionResult(Source, "v1", [table]);
        var result = await new SpreadsheetDocumentExtractor(new Stub(structured)).ExtractAsync(Source, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        var row = Assert.Single(result.Segments, segment => segment.Text == "Проба: ЛБ-09\tПористость, %: 17");
        Assert.Equal(1, row.Table!.StartRow);
        Assert.Equal(2, row.Table.EndRow);
        Assert.Equal(1, row.Table.StartColumn);
        Assert.Equal(3, row.Table.EndColumn);
    }

    [Theory]
    [InlineData(SpreadsheetDiagnosticCode.InvalidEncoding, ExtractionErrorCode.InvalidEncoding)]
    [InlineData(SpreadsheetDiagnosticCode.LimitExceeded, ExtractionErrorCode.LimitExceeded)]
    [InlineData(SpreadsheetDiagnosticCode.InvalidStructure, ExtractionErrorCode.CorruptFile)]
    public async Task SpreadsheetErrorsCannotBecomeSuccessfulExtraction(SpreadsheetDiagnosticCode code, ExtractionErrorCode expected)
    {
        var structured = new SpreadsheetExtractionResult(Source, "v1", [], [new(code, SpreadsheetDiagnosticSeverity.Error)]);
        var result = await new SpreadsheetDocumentExtractor(new Stub(structured)).ExtractAsync(Source, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        Assert.False(result.CanIndex);
        Assert.Equal(expected, Assert.Single(result.Errors).Code);
        Assert.Empty(result.Segments);
    }

    private sealed class Stub(SpreadsheetExtractionResult result) : ISpreadsheetExtractor
    {
        public string Version => "v1";
        public bool Supports(string extension) => true;
        public Task<SpreadsheetExtractionResult> ExtractAsync(ExtractionSource source, ReadOnlyMemory<byte> content, CancellationToken token) => Task.FromResult(result);
    }
}
