using doc_reader.Application.Models;
using Xunit;

namespace doc_reader.Tests;

public sealed class SpreadsheetExtractionContractTests
{
    private static ExtractionSource Source() => new("server-document", "пробы.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", new string('a', 64));

    [Fact]
    public void RussianHeadersAndExactRawValuesStayAtTheirOriginalCoordinates()
    {
        var headers = new[] { new SpreadsheetCell(1, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "Проба"),
            new SpreadsheetCell(2, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "Пористость, %") };
        var rows = new[] { new SpreadsheetRow(2, headers), new SpreadsheetRow(7, [
            new(1, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "К-17"),
            new(2, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Number, "17.123456789012345678901")]) };
        var table = new ExtractedSpreadsheetTable("table-1", "Геология", rows,
            [new(1, headerRow: 2), new(2, headerRow: 2, unitText: "%", unitSourceRow: 2, unitStatus: SpreadsheetUnitStatus.Recognized)]);
        var source = Source(); var result = new SpreadsheetExtractionResult(source, "v1", [table]);
        headers[0] = new(1, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "changed"); rows[1] = new(8, []);
        Assert.Same(source, result.Source);
        Assert.Equal("Геология", table.SheetName); Assert.Equal(7, table.Rows[1].Number);
        Assert.Equal("Проба", table.Rows[0].Cells[0].RawValue);
        Assert.Equal(2, table.Rows[1].Cells[1].Column);
        Assert.Equal("17.123456789012345678901", table.Rows[1].Cells[1].RawValue);
        Assert.Equal(2, table.Columns[1].HeaderRow); Assert.Equal("%", table.Columns[1].UnitText);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void MissingBlankAndEmptyTextAreDistinctWithoutInferringTypes()
    {
        var row = new SpreadsheetRow(1, [
            new(1, SpreadsheetCellPresence.Missing, SpreadsheetValueKind.Blank),
            new(2, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Blank),
            new(3, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, ""),
            new(4, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "1,234"),
            new(5, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "не измерено")]);
        Assert.Equal(SpreadsheetCellPresence.Missing, row.Cells[0].Presence);
        Assert.Equal(SpreadsheetCellPresence.Present, row.Cells[1].Presence);
        Assert.Null(row.Cells[1].RawValue); Assert.Equal("", row.Cells[2].RawValue);
        Assert.Equal("1,234", row.Cells[3].RawValue); Assert.Equal(SpreadsheetValueKind.Text, row.Cells[3].Kind);
        Assert.Equal("не измерено", row.Cells[4].RawValue);
    }

    [Fact]
    public void FormulaCacheIsSeparateAndRequiresLocatedWarning()
    {
        var formula = new SpreadsheetFormula("SUM(B2:B4)", true, SpreadsheetValueKind.Number, "17.5");
        var table = new ExtractedSpreadsheetTable("sheet-1", "Лист", [new(6, [new(3, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Unknown, formula: formula)])]);
        Assert.Throws<ArgumentException>(() => new SpreadsheetExtractionResult(Source(), "v1", [table]));
        var result = new SpreadsheetExtractionResult(Source(), "v1", [table],
            [new(SpreadsheetDiagnosticCode.FormulaNotEvaluated, SpreadsheetDiagnosticSeverity.Warning, "sheet-1", 6, 3)]);
        var saved = result.Tables[0].Rows[0].Cells[0];
        Assert.Null(saved.RawValue); Assert.Equal("SUM(B2:B4)", saved.Formula!.Expression);
        Assert.Equal("17.5", saved.Formula.CachedRawValue); Assert.True(saved.Formula.HasCachedValue);
        Assert.False(new SpreadsheetFormula("A1+1", false).HasCachedValue);
    }

    [Theory]
    [InlineData(SpreadsheetUnitStatus.Unverified, SpreadsheetDiagnosticCode.UnverifiedUnit)]
    [InlineData(SpreadsheetUnitStatus.Unsupported, SpreadsheetDiagnosticCode.UnsupportedUnit)]
    [InlineData(SpreadsheetUnitStatus.Ambiguous, SpreadsheetDiagnosticCode.AmbiguousUnit)]
    public void UnresolvedUnitRequiresDiagnosticAtItsSourceCell(SpreadsheetUnitStatus status, SpreadsheetDiagnosticCode code)
    {
        var table = new ExtractedSpreadsheetTable("t", null, [new(2, [new(4, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "Плотность (unit?)")])],
            [new(4, headerRow: 2, unitText: "unit?", unitSourceRow: 2, unitStatus: status)]);
        Assert.Throws<ArgumentException>(() => new SpreadsheetExtractionResult(Source(), "v1", [table]));
        var result = new SpreadsheetExtractionResult(Source(), "v1", [table], [new(code, SpreadsheetDiagnosticSeverity.Warning, "t", 2, 4)]);
        Assert.Equal(code, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void InvalidOrAmbiguousStructureCannotBePresentedAsValidCoordinates()
    {
        Assert.Throws<ArgumentException>(() => new SpreadsheetCell(0, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "x"));
        Assert.Throws<ArgumentException>(() => new SpreadsheetCell(1, SpreadsheetCellPresence.Missing, SpreadsheetValueKind.Text, "x"));
        Assert.Throws<ArgumentException>(() => new SpreadsheetCell(1, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Number));
        Assert.Throws<ArgumentException>(() => new SpreadsheetFormula("A1", false, SpreadsheetValueKind.Number, "1"));
        Assert.Throws<ArgumentException>(() => new SpreadsheetRow(1, [new(1, SpreadsheetCellPresence.Missing, SpreadsheetValueKind.Blank), new(1, SpreadsheetCellPresence.Missing, SpreadsheetValueKind.Blank)]));
        Assert.Throws<ArgumentException>(() => new ExtractedSpreadsheetTable("t", null, [new(2, []), new(1, [])]));
        Assert.Throws<ArgumentException>(() => new ExtractedSpreadsheetTable("../private.csv", null, []));
        Assert.Throws<ArgumentException>(() => new ExtractedSpreadsheetTable("t", null, [new(1, [])], [new(1, headerRow: 1)]));
        var table = new ExtractedSpreadsheetTable("t", null, []);
        Assert.Throws<ArgumentException>(() => new SpreadsheetExtractionResult(Source(), "v1", [table, table]));
        Assert.Throws<ArgumentException>(() => new SpreadsheetExtractionResult(Source(), "v1", [table], [new(SpreadsheetDiagnosticCode.InvalidStructure, SpreadsheetDiagnosticSeverity.Error, "other")]));
        var failed = new SpreadsheetExtractionResult(Source(), "v1", [], [new(SpreadsheetDiagnosticCode.InvalidStructure, SpreadsheetDiagnosticSeverity.Error)]);
        Assert.True(failed.HasErrors);
    }
}
