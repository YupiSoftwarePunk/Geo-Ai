using System.Text;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Documents;
using Xunit;

namespace doc_reader.Tests;

public sealed class CsvSpreadsheetExtractorTests
{
    private static readonly ExtractionSource Source = new("doc", "таблица.csv", "text/csv", new string('a', 64));
    private static CsvExtractionOptions Options(char? delimiter = null, int? header = null) => new()
    {
        MaxBytes = 10000,
        MaxRows = 100,
        MaxColumns = 20,
        MaxCells = 1000,
        Delimiter = delimiter,
        HeaderRow = header
    };
    private static Task<SpreadsheetExtractionResult> Extract(string text, CsvExtractionOptions? options = null) =>
        new CsvSpreadsheetExtractor(options ?? Options()).ExtractAsync(Source, Encoding.UTF8.GetBytes(text), CancellationToken.None);

    [Theory]
    [InlineData(',')]
    [InlineData(';')]
    [InlineData('\t')]
    public async Task DetectsUnambiguousDelimiterAndRetainsCoordinates(char delimiter)
    {
        var result = await Extract($"Проба{delimiter}Пористость\nК-17{delimiter}17.25", Options(header: 1));
        Assert.False(result.HasErrors);
        var table = Assert.Single(result.Tables);
        Assert.Equal("Проба", table.Rows[0].Cells[0].RawValue);
        Assert.Equal("17.25", table.Rows[1].Cells[1].RawValue);
        Assert.Equal(SpreadsheetValueKind.Text, table.Rows[1].Cells[1].Kind);
        Assert.Equal(1, table.Columns[1].HeaderRow);
        Assert.Same(Source, result.Source);
    }

    [Fact]
    public async Task QuotedValuesAndEmptyFieldsRemainDistinct()
    {
        var result = await Extract("имя;значение;примечание\r\n\"К;17\";;\"\"\r\n\"строка\r\nвторая\";\"он сказал \"\"да\"\"\";x", Options(';', 1));
        Assert.False(result.HasErrors);
        var rows = Assert.Single(result.Tables).Rows;
        Assert.Equal("К;17", rows[1].Cells[0].RawValue);
        Assert.Equal(SpreadsheetValueKind.Blank, rows[1].Cells[1].Kind);
        Assert.Equal(SpreadsheetValueKind.Text, rows[1].Cells[2].Kind);
        Assert.Equal("", rows[1].Cells[2].RawValue);
        Assert.Equal("строка\r\nвторая", rows[2].Cells[0].RawValue);
        Assert.Equal("он сказал \"да\"", rows[2].Cells[1].RawValue);
    }

    [Fact]
    public async Task AmbiguousDelimiterRequiresAnExplicitChoice()
    {
        var result = await Extract("a,b;c\n1,2;3");
        Assert.True(result.HasErrors);
        Assert.Equal(SpreadsheetDiagnosticCode.AmbiguousDelimiter, Assert.Single(result.Diagnostics).Code);
        Assert.False((await Extract("a,b;c\n1,2;3", Options(';'))).HasErrors);
        Assert.True((await Extract("одно поле")).HasErrors);
    }

    [Theory]
    [InlineData("a;\"unclosed")]
    [InlineData("a;un\"quoted")]
    [InlineData("a;\"x\"extra")]
    public async Task MalformedCsvIsAnErrorWithoutPartialTable(string text)
    {
        var result = await Extract(text, Options(';'));
        Assert.Empty(result.Tables);
        Assert.Equal(SpreadsheetDiagnosticCode.InvalidStructure, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public async Task AmbiguousHeadersAndRaggedRowsHaveLocatedWarnings()
    {
        var result = await Extract("имя;ИМЯ;\nзначение;2", Options(';', 1));
        Assert.False(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == SpreadsheetDiagnosticCode.AmbiguousHeader && d.Row == 1 && d.Column == 2);
        Assert.Contains(result.Diagnostics, d => d.Code == SpreadsheetDiagnosticCode.AmbiguousHeader && d.Row == 1 && d.Column == 3);
        Assert.Contains(result.Diagnostics, d => d.Code == SpreadsheetDiagnosticCode.InvalidStructure && d.Row == 2);
    }

    [Fact]
    public async Task EncodingIsStrictAndLegacyMustBeExplicit()
    {
        var cp = CodePagesEncodingProvider.Instance.GetEncoding(1251)!;
        var bytes = cp.GetBytes("проба;значение\nК;12");
        var failed = await new CsvSpreadsheetExtractor(Options(';')).ExtractAsync(Source, bytes, CancellationToken.None);
        Assert.Equal(SpreadsheetDiagnosticCode.InvalidEncoding, Assert.Single(failed.Diagnostics).Code);
        var result = await new CsvSpreadsheetExtractor(Options(';') with { Encoding = TextFileEncoding.Windows1251 }).ExtractAsync(Source, bytes, CancellationToken.None);
        Assert.Equal("проба", result.Tables[0].Rows[0].Cells[0].RawValue);
        Assert.Contains(result.Diagnostics, d => d.Code == SpreadsheetDiagnosticCode.LegacyEncodingUsed);
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("проба;да")).ToArray();
        var bom = await new CsvSpreadsheetExtractor(Options(';') with { Encoding = TextFileEncoding.Windows1251 }).ExtractAsync(Source, utf16, CancellationToken.None);
        Assert.Equal("проба", bom.Tables[0].Rows[0].Cells[0].RawValue);
        Assert.Empty(bom.Diagnostics);
    }

    [Fact]
    public async Task AllConfiguredLimitsRejectInsteadOfReturningPartialResults()
    {
        var configurations = new[] { Options(';') with { MaxBytes = 3 }, Options(';') with { MaxRows = 1 },
            Options(';') with { MaxColumns = 1 }, Options(';') with { MaxCells = 3 } };
        foreach (var configuration in configurations)
        {
            var result = await Extract("a;b\nc;d", configuration);
            Assert.Empty(result.Tables);
            Assert.Equal(SpreadsheetDiagnosticCode.LimitExceeded, Assert.Single(result.Diagnostics).Code);
        }
    }

    [Fact]
    public async Task CancellationAndInvalidHeaderAreHandled()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CsvSpreadsheetExtractor(Options(';'))
            .ExtractAsync(Source, Encoding.UTF8.GetBytes("a;b"), new CancellationToken(true)));
        var result = await Extract("a;b", Options(';', 2));
        Assert.Equal(SpreadsheetDiagnosticCode.InvalidStructure, Assert.Single(result.Diagnostics).Code);
    }
}
