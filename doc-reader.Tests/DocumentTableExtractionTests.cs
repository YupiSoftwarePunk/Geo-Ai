using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using doc_reader.Infrastructure.Documents;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;
using Xunit;

namespace doc_reader.Tests;

public sealed class DocumentTableExtractionTests
{
    [Fact]
    public void CorpusTablesReachProductionExtractionWithoutMovingColumns()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        var word = DocumentLoader.ExtractSnapshot(File.ReadAllBytes(Path.Combine(root, "sampling.docx")), ".docx", default);
        Assert.Contains("Проба\tМатериал", word);
        Assert.Contains("УП-07\tУчебный песчаник", word);
        Assert.True(word.IndexOf("Интервал", StringComparison.Ordinal) < word.IndexOf("Проба\t", StringComparison.Ordinal));
        var sheet = DocumentLoader.ExtractSnapshot(File.ReadAllBytes(Path.Combine(root, "laboratory.xlsx")), ".xlsx", default);
        Assert.Contains("Проба\tПримечание\tПористость, %", sheet);
        Assert.Contains("ЛБ-09\t\t17", sheet);
        Assert.DoesNotContain("ЛБ-09\t17", sheet);
    }

    [Theory]
    [InlineData("sampling.docx", "УП-07\tУчебный песчаник")]
    [InlineData("laboratory.xlsx", "столбец 1: ЛБ-09\tстолбец 3: 17")]
    public async Task CatalogReaderRetainsTableEvidenceInFragments(string file, string expected)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        var options = doc_reader.Infrastructure.Configuration.BackendOptions.Read(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), root)
            with
        { Storage = new(root, root), Extraction = DocumentExtractionIntegrationTests.ArchiveLimits with
            { Xlsx = new XlsxExtractionOptions { MaxBytes = 1000000, MaxUncompressedBytes = 10000000, MaxArchiveEntries = 100, MaxSheets = 20, MaxRows = 1000, MaxColumns = 100, MaxCells = 10000 } } };
        var snapshot = await new DocumentContentReader(options, settings: TestDocumentLimits.Settings).ReadAsync(file, default);
        Assert.Contains(expected, snapshot.Text);
        Assert.Contains(snapshot.Fragments, fragment => fragment.Text.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void WordRetainsBlockOrderEmptyCellsAndNestedTables()
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            static W.Paragraph P(string text) => new(new W.Run(new W.Text(text)));
            var table = new W.Table(new W.TableRow(new W.TableCell(P("левая")), new W.TableCell(P("")),
                new W.TableCell(P("правая"), new W.Table(new W.TableRow(new W.TableCell(P("вложенная")))))));
            document.AddMainDocumentPart().Document = new W.Document(new W.Body(P("до"), table, P("после")));
        }
        var text = DocumentLoader.ExtractSnapshot(stream.ToArray(), ".docx", default);
        Assert.Equal(string.Join(Environment.NewLine, "до", "левая\t\tправая", "вложенная", "после"), text);
        Assert.Equal(1, text.Split("вложенная").Length - 1);
    }

    [Theory]
    [InlineData("C2", "\t\tзначение")]
    [InlineData("AA2", "\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\tзначение")]
    [InlineData(null, "значение")]
    public void SpreadsheetRestoresLeadingGapsAndSupportsImplicitAddresses(string? address, string expected)
    {
        var text = DocumentLoader.ExtractSnapshot(Workbook(address), ".xlsx", default);
        Assert.Equal("Sheet: Таблица" + Environment.NewLine + expected, text);
    }

    [Theory]
    [InlineData("XFE2")]
    [InlineData("A0")]
    [InlineData("A1048577")]
    [InlineData("A-1")]
    [InlineData("999")]
    public void InvalidSpreadsheetAddressesAreRejectedInsteadOfMovingValues(string address) =>
        Assert.Throws<InvalidDataException>(() => DocumentLoader.ExtractSnapshot(Workbook(address), ".xlsx", default));

    private static byte[] Workbook(string? address)
    {
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart(); workbook.Workbook = new S.Workbook();
            var worksheet = workbook.AddNewPart<WorksheetPart>();
            var cell = new S.Cell(new S.InlineString(new S.Text("значение"))) { DataType = S.CellValues.InlineString };
            if (address is not null) cell.CellReference = address;
            worksheet.Worksheet = new S.Worksheet(new S.SheetData(new S.Row(cell) { RowIndex = 2 }));
            workbook.Workbook.Append(new S.Sheets(new S.Sheet { Id = workbook.GetIdOfPart(worksheet), SheetId = 1, Name = "Таблица" }));
        }
        return stream.ToArray();
    }
}
