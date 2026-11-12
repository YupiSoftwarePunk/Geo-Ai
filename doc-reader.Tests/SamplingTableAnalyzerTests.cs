using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Infrastructure.Documents;
using System.Text;
using Xunit;

namespace doc_reader.Tests;

public sealed class SamplingTableAnalyzerTests
{
    internal static readonly Guid DocumentId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    internal const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Fact]
    public void ComparisonGapsMissingAndAnomaliesAreDeterministicAndPointToSourceCells()
    {
        var snapshot = Snapshot(); var request = Request(); var analyzer = new SamplingTableAnalyzer();
        var result = analyzer.Analyze(snapshot, request);
        Assert.Equal(1m, Assert.Single(result.Gaps).From);
        Assert.Equal(2m, result.Gaps[0].To);
        Assert.Equal(1m, result.Gaps[0].Length);
        Assert.Equal(3, result.Gaps[0].PreviousEnd.Row); Assert.Equal(2, result.Gaps[0].PreviousEnd.Column);
        Assert.Equal(4, result.Gaps[0].NextStart.Row); Assert.Equal(1, result.Gaps[0].NextStart.Column);
        Assert.Equal(5, Assert.Single(result.MissingValues).Cell.Row);
        Assert.Equal(9m, Assert.Single(result.Anomalies).Value);
        Assert.Equal(4, result.Anomalies[0].Cell.Row); Assert.Equal(3, result.Anomalies[0].Cell.Column);
        Assert.Equal(7m, result.Comparison!.Difference); Assert.Equal(3, result.Comparison.FirstCell.Row); Assert.Equal(4, result.Comparison.LastCell.Row);
        Assert.Equal(DocumentId, result.Comparison.FirstCell.DocumentId); Assert.Equal(Hash, result.Comparison.FirstCell.ContentHash);
        Assert.Equal("Керн", result.Comparison.FirstCell.Sheet); Assert.Equal(8m, result.AnomalyMaximum);
        Assert.Equal("test", result.ExtractorVersion); Assert.Equal("fixture", result.SourceId); Assert.Equal(request.Rows, result.Criteria.Rows);
        Assert.Equal("К-1", result.GroupValue); Assert.Equal(3, result.GroupCells.Count); Assert.Equal(5, result.GroupCells[0].Column);
        Assert.Contains("last - first", result.Method);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(result), System.Text.Json.JsonSerializer.Serialize(analyzer.Analyze(snapshot, request)));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("1,2.3")]
    [InlineData("1e9999")]
    public void InvalidNumericValuesAreRejectedBeforeResults(string value)
    {
        Assert.Throws<ArgumentException>(() => new SamplingTableAnalyzer().Analyze(Snapshot(firstValue: value), Request()));
    }

    [Fact]
    public void AmbiguousUnitsMismatchAndMissingCriteriaRequireClarification()
    {
        var analyzer = new SamplingTableAnalyzer(); var request = Request();
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(Snapshot(), request with { ValueUnit = "г/т" }));
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(Snapshot(unitStatus: SpreadsheetUnitStatus.Unspecified, valueHeader: "Содержание"), request));
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(Snapshot(), request with { AnomalyMinimum = null, AnomalyMaximum = null }));
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(Snapshot(), request with { AnomalyMinimum = 9, AnomalyMaximum = 8 }));
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(Snapshot(), request with { ContentHash = new string('b', 64) }));
    }

    [Fact]
    public void EmptyDuplicateAndExcessRowsAreRejected()
    {
        var analyzer = new SamplingTableAnalyzer(); var request = Request(); var table = Snapshot();
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(table, request with { Rows = [] }));
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(table, request with { Rows = [3, 3] }));
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(table, request with { MaxRows = 2 }));
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(table, request with { Rows = [99] }));
    }

    [Fact]
    public void SequenceBreakUsesExplicitStepAndReturnsBothCells()
    {
        var result = new SamplingTableAnalyzer().Analyze(Snapshot(), Request() with { SequenceColumn = 4, ExpectedSequenceStep = 1 });
        var gap = Assert.Single(result.SequenceBreaks);
        Assert.Equal(102m, gap.Previous); Assert.Equal(104m, gap.Next);
        Assert.Equal(4, gap.PreviousCell.Row); Assert.Equal(5, gap.NextCell.Row); Assert.Equal(4, gap.NextCell.Column);
        Assert.Throws<ArgumentException>(() => new SamplingTableAnalyzer().Analyze(Snapshot(), Request() with { SequenceColumn = 4 }));
    }

    [Fact]
    public void OverlappingIntervalsAndUnsupportedFormulaAreRejected()
    {
        var analyzer = new SamplingTableAnalyzer();
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(Snapshot(secondStart: "0.5"), Request()));
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(Snapshot(formula: true), Request()));
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(Snapshot(booleanValue: true), Request()));
        Assert.Throws<ArgumentException>(() => analyzer.Analyze(Snapshot(secondGroup: "К-2"), Request()));
    }

    [Fact]
    public void SpreadsheetExponentNumberIsParsedWithoutFloatingPointRounding()
    {
        var result = new SamplingTableAnalyzer().Analyze(Snapshot(firstValue: "2e0"), Request());
        Assert.Equal(7m, result.Comparison!.Difference);
    }

    [Fact]
    public async Task ExtractedRussianCsvPreservesCellsAndUsesExplicitDecimalFormat()
    {
        var csv = "Начало (м);Конец (м);Содержание (%);Скважина\n0;1;2,5;К-1\n2;3;9,5;К-1";
        var bytes = Encoding.UTF8.GetBytes(csv);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var source = new ExtractionSource("csv-fixture", "пробы.csv", "text/csv", hash);
        var extractor = new CsvSpreadsheetExtractor(new() { MaxBytes = 1000, MaxRows = 10, MaxColumns = 4, MaxCells = 40, HeaderRow = 1, Delimiter = ';' });
        var snapshot = await extractor.ExtractAsync(source, bytes, default);
        var request = new SamplingAnalysisRequest(DocumentId, hash, "csv-1", 1, 2, 3, 4, [2, 3], "м", "%", "ru-RU", 2, 0, 8);
        var result = new SamplingTableAnalyzer().Analyze(snapshot, request);
        Assert.Equal(7m, result.Comparison!.Difference);
        Assert.Equal(9.5m, Assert.Single(result.Anomalies).Value);
        Assert.Equal(3, Assert.Single(result.Gaps).NextStart.Row); Assert.Equal(1, result.Gaps[0].NextStart.Column);
        Assert.Equal(3, result.Anomalies[0].Cell.Row); Assert.Equal(3, result.Anomalies[0].Cell.Column);
    }

    internal static SamplingAnalysisRequest Request() => new(DocumentId, Hash, "sheet-1", 1, 2, 3, 5, [3, 4, 5], "м", "%", "invariant", 3, 0, 8);

    internal static SpreadsheetExtractionResult Snapshot(string firstValue = "2", string secondStart = "2", bool formula = false, bool booleanValue = false,
        SpreadsheetUnitStatus unitStatus = SpreadsheetUnitStatus.Recognized, string valueHeader = "Содержание (%)", string secondGroup = "К-1")
    {
        SpreadsheetCell Text(int col, string value) => new(col, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, value);
        SpreadsheetCell Number(int col, string value) => new(col, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Number, value);
        var rows = new[]
        {
            new SpreadsheetRow(1, [Text(1, "Начало (м)"), Text(2, "Конец (м)"), Text(3, valueHeader), Text(4, "Номер"), Text(5, "Скважина")]),
            new SpreadsheetRow(3, [Number(1, "0"), Number(2, "1"), formula
                ? new(3, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Unknown, formula: new SpreadsheetFormula("SUM(A1:A2)", false))
                : booleanValue ? new(3, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Boolean, "1") : Number(3, firstValue), Number(4, "101"), Text(5, "К-1")]),
            new SpreadsheetRow(4, [Number(1, secondStart), Number(2, "3"), Number(3, "9"), Number(4, "102"), Text(5, secondGroup)]),
            new SpreadsheetRow(5, [Number(1, "3"), Number(2, "4"), new(3, SpreadsheetCellPresence.Missing, SpreadsheetValueKind.Blank), Number(4, "104"), Text(5, "К-1")])
        };
        var columns = new[] { new SpreadsheetColumn(1, 1, "м", 1, SpreadsheetUnitStatus.Recognized),
            new SpreadsheetColumn(2, 1, "м", 1, SpreadsheetUnitStatus.Recognized),
            unitStatus == SpreadsheetUnitStatus.Unspecified ? new SpreadsheetColumn(3, 1) : new SpreadsheetColumn(3, 1, "%", 1, unitStatus), new SpreadsheetColumn(4, 1), new SpreadsheetColumn(5, 1) };
        var table = new ExtractedSpreadsheetTable("sheet-1", "Керн", rows, columns);
        var diagnostics = formula ? new[] { new SpreadsheetDiagnostic(SpreadsheetDiagnosticCode.FormulaNotEvaluated, SpreadsheetDiagnosticSeverity.Warning, "sheet-1", 3, 3) } : [];
        return new(new("fixture", "samples.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", Hash), "test", [table], diagnostics);
    }
}
