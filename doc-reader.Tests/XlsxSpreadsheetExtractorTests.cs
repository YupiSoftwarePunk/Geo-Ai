using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Documents;
using S = DocumentFormat.OpenXml.Spreadsheet;
using Xunit;

namespace doc_reader.Tests;

public sealed class XlsxSpreadsheetExtractorTests
{
    private static readonly ExtractionSource Source = new("doc", "таблица.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", new string('a', 64));
    private static XlsxExtractionOptions Options() => new()
    {
        MaxBytes = 1000000,
        MaxUncompressedBytes = 1000000,
        MaxArchiveEntries = 100,
        MaxSheets = 4,
        MaxRows = 20,
        MaxColumns = 20,
        MaxCells = 50
    };

    [Fact]
    public async Task MultipleSheetsPreserveCellsGapsAndSourceTypes()
    {
        var result = await Extract(Workbook());
        Assert.False(result.HasErrors);
        Assert.Equal(2, result.Tables.Count);
        Assert.Same(Source, result.Source);
        var first = result.Tables[0];
        Assert.Equal("Скважины", first.SheetName);
        Assert.Equal(2, first.Rows[0].Number);
        Assert.Equal("Проба", first.Rows[0].Cells[0].RawValue);
        Assert.Equal(3, first.Rows[0].Cells[1].Column);
        Assert.Equal("Пористость, %", first.Rows[0].Cells[1].RawValue);
        Assert.Equal("17.1234567890123456789", first.Rows[1].Cells[1].RawValue);
        Assert.Equal(SpreadsheetValueKind.Number, first.Rows[1].Cells[1].Kind);
        Assert.Equal(SpreadsheetValueKind.Blank, first.Rows[1].Cells[0].Kind);
        Assert.Equal("текст вместо числа", result.Tables[1].Rows[0].Cells[0].RawValue);
        Assert.Empty(first.Columns);
    }

    [Fact]
    public async Task ExplicitHeaderRowUsesOnlyActualCells()
    {
        var result = await Extract(Workbook(), Options() with { HeaderRow = 2 });
        Assert.False(result.HasErrors);
        Assert.Equal(new[] { 1, 3 }, result.Tables[0].Columns.Select(column => column.Number));
        Assert.All(result.Tables[0].Columns, column => Assert.Equal(2, column.HeaderRow));
        Assert.All(result.Tables[0].Columns, column => Assert.Null(column.UnitText));
        Assert.True((await Extract(Workbook(), Options() with { HeaderRow = 1 })).HasErrors);
    }

    [Fact]
    public async Task ExplicitUnitRowIsRetainedButNeverConsideredVerified()
    {
        var result = await Extract(Workbook(), Options() with { UnitRow = 2 });
        Assert.False(result.HasErrors);
        var column = result.Tables[0].Columns.Single(item => item.Number == 3);
        Assert.Equal("Пористость, %", column.UnitText);
        Assert.Equal(SpreadsheetUnitStatus.Unverified, column.UnitStatus);
        Assert.Contains(result.Diagnostics, warning => warning.Code == SpreadsheetDiagnosticCode.UnverifiedUnit && warning.Row == 2 && warning.Column == 3);
        Assert.True((await Extract(Workbook(), Options() with { UnitRow = 1 })).HasErrors);
    }

    [Fact]
    public async Task FormulaAndCachedValueAreSeparatedWithWarning()
    {
        var result = await Extract(Workbook(formula: true));
        var cell = result.Tables[0].Rows[1].Cells[1];
        Assert.Equal(SpreadsheetValueKind.Unknown, cell.Kind);
        Assert.Null(cell.RawValue);
        Assert.Equal("1+1", cell.Formula!.Expression);
        Assert.Equal("2", cell.Formula.CachedRawValue);
        Assert.Contains(result.Diagnostics, warning => warning.Code == SpreadsheetDiagnosticCode.FormulaNotEvaluated && warning.Row == 3 && warning.Column == 3);
    }

    [Fact]
    public async Task SharedFormulaWithoutExpressionDoesNotExposeCachedValue()
    {
        using var stream = new MemoryStream();
        stream.Write(Workbook());
        stream.Position = 0;
        using (var document = SpreadsheetDocument.Open(stream, true))
        {
            var cell = document.WorkbookPart!.WorksheetParts.First().Worksheet!.Descendants<S.Cell>()
                .Single(item => item.CellReference?.Value == "C3");
            cell.CellFormula = new S.CellFormula { FormulaType = S.CellFormulaValues.Shared, SharedIndex = 0 };
        }
        var result = await Extract(stream.ToArray());
        Assert.False(result.HasErrors);
        var value = result.Tables[0].Rows[1].Cells[1];
        Assert.Equal(SpreadsheetValueKind.Unknown, value.Kind);
        Assert.Equal("", value.RawValue);
        Assert.Contains(result.Diagnostics, item => item.Code == SpreadsheetDiagnosticCode.UnsupportedFeature && item.Row == 3 && item.Column == 3);
        Assert.Contains(result.Diagnostics, item => item.Code == SpreadsheetDiagnosticCode.FormulaNotEvaluated && item.Row == 3 && item.Column == 3);
    }

    [Fact]
    public async Task ExternalRelationshipIsReportedWithoutRequestOrAddressInDiagnostics()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stream = new MemoryStream();
        stream.Write(Workbook(formula: true));
        stream.Position = 0;
        using (var document = SpreadsheetDocument.Open(stream, true))
            document.WorkbookPart!.AddExternalRelationship("http://schemas.openxmlformats.org/officeDocument/2006/relationships/externalLinkPath",
                new Uri($"http://127.0.0.1:{port}/private-token"));
        var result = await Extract(stream.ToArray());
        Assert.False(result.HasErrors);
        Assert.Contains(result.Diagnostics, warning => warning.Code == SpreadsheetDiagnosticCode.ExternalReference);
        Assert.DoesNotContain("private-token", JsonSerializer.Serialize(result.Diagnostics));
        Assert.False(listener.Pending());
    }

    [Fact]
    public async Task MacroContentInXlsxIsRejectedWithoutPartialResults()
    {
        using var stream = new MemoryStream();
        stream.Write(Workbook());
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, true))
        using (var output = zip.CreateEntry("xl/vbaProject.bin").Open()) output.Write([1, 2, 3]);
        var result = await Extract(stream.ToArray());
        Assert.Empty(result.Tables);
        Assert.Equal(SpreadsheetDiagnosticCode.MacroContent, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("A0")]
    [InlineData("XFE3")]
    [InlineData("C4")]
    [InlineData("")]
    public async Task BadOrMismatchedCoordinatesDoNotProducePartialTables(string reference)
    {
        var result = await Extract(Workbook(address: reference));
        Assert.True(result.HasErrors);
        Assert.Empty(result.Tables);
        Assert.Equal(SpreadsheetDiagnosticCode.InvalidStructure, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public async Task LimitsAndCorruptArchivesAreReported()
    {
        var workbook = Workbook();
        var limits = new[] { Options() with { MaxBytes = 1 }, Options() with { MaxUncompressedBytes = 1 },
            Options() with { MaxArchiveEntries = 1 }, Options() with { MaxSheets = 1 },
            Options() with { MaxRows = 1 }, Options() with { MaxColumns = 2 }, Options() with { MaxCells = 1 } };
        foreach (var limit in limits)
        {
            var result = await Extract(workbook, limit);
            Assert.Empty(result.Tables);
            Assert.Equal(SpreadsheetDiagnosticCode.LimitExceeded, Assert.Single(result.Diagnostics).Code);
        }
        var corrupt = await Extract([1, 2, 3]);
        Assert.Empty(corrupt.Tables);
        Assert.Equal(SpreadsheetDiagnosticCode.InvalidStructure, Assert.Single(corrupt.Diagnostics).Code);
    }

    private static Task<SpreadsheetExtractionResult> Extract(byte[] bytes, XlsxExtractionOptions? options = null) =>
        new XlsxSpreadsheetExtractor(options ?? Options()).ExtractAsync(Source, bytes, CancellationToken.None);

    private static byte[] Workbook(bool formula = false, string address = "C3")
    {
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new S.Workbook();
            var shared = workbook.AddNewPart<SharedStringTablePart>();
            shared.SharedStringTable = new S.SharedStringTable(new S.SharedStringItem(new S.Text("Проба")));
            var first = workbook.AddNewPart<WorksheetPart>();
            var number = new S.Cell { CellReference = address, DataType = S.CellValues.Number, CellValue = new S.CellValue(formula ? "2" : "17.1234567890123456789") };
            if (formula) number.CellFormula = new S.CellFormula("1+1");
            first.Worksheet = new S.Worksheet(new S.SheetData(
                new S.Row(new S.Cell { CellReference = "A2", DataType = S.CellValues.SharedString, CellValue = new S.CellValue("0") },
                    new S.Cell(new S.InlineString(new S.Text("Пористость, %"))) { CellReference = "C2", DataType = S.CellValues.InlineString })
                { RowIndex = 2 },
                new S.Row(new S.Cell { CellReference = "A3" }, number) { RowIndex = 3 }));
            var second = workbook.AddNewPart<WorksheetPart>();
            second.Worksheet = new S.Worksheet(new S.SheetData(new S.Row(
                new S.Cell(new S.InlineString(new S.Text("текст вместо числа"))) { CellReference = "B2", DataType = S.CellValues.InlineString })
            { RowIndex = 2 }));
            workbook.Workbook.Append(new S.Sheets(
                new S.Sheet { Id = workbook.GetIdOfPart(first), SheetId = 1, Name = "Скважины" },
                new S.Sheet { Id = workbook.GetIdOfPart(second), SheetId = 2, Name = "Данные" }));
        }
        return stream.ToArray();
    }
}
