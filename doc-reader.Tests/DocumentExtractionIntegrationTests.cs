using System.Security.Cryptography;
using System.Text;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class DocumentExtractionIntegrationTests
{
    [Theory]
    [InlineData("file.txt", "abcdef")]
    [InlineData("file.rtf", "{\\rtf1 abcdef}")]
    public async Task TextAndRtfEnforceOutputLimit(string name, string value)
    {
        var result = await new DocumentTextExtractor(new DocumentExtractionOptions(MaxCharacters: 2))
            .ExtractAsync(new("id", name, "text/plain", new string('a', 64)), Encoding.UTF8.GetBytes(value), default);
        Assert.Contains(result.Errors, error => error.Code == ExtractionErrorCode.LimitExceeded);
        Assert.Empty(result.Segments);
    }

    [Fact]
    public async Task SpreadsheetSegmentsEnforceLimitWhileBuildingResult()
    {
        var parser = new CsvSpreadsheetExtractor(new CsvExtractionOptions { MaxBytes = 100, MaxRows = 10, MaxColumns = 5, MaxCells = 50, Delimiter = ',' });
        var result = await new DocumentTextExtractor(new DocumentExtractionOptions(MaxSegments: 1), [parser])
            .ExtractAsync(new("id", "file.csv", "text/csv", new string('a', 64)), Encoding.UTF8.GetBytes("a,b\n1,2"), default);
        Assert.Contains(result.Errors, error => error.Code == ExtractionErrorCode.LimitExceeded);
        Assert.Empty(result.Segments);
    }

    [Fact]
    public async Task ChunkingBoundaryRunsBeforeSplittingAndPreservesAccessFailures()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        var reader = new DocumentContentReader(Options(root), settings: TestDocumentLimits.Settings);
        var calls = 0;
        var snapshot = await reader.ReadAsync("glossary.txt", _ => { calls++; return Task.CompletedTask; }, default);
        Assert.Equal(1, calls);
        Assert.NotEmpty(snapshot.Fragments);
        await Assert.ThrowsAsync<DocumentFileChangedException>(() => reader.ReadAsync("glossary.txt",
            _ => throw new DocumentFileChangedException(), default));
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync("glossary.txt", token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, cancellation.Token));
    }

    [Fact]
    public async Task ContentReaderRejectsExcessFragmentsAndSpreadsheetSnapshotBytes()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        var options = Options(root);
        var reader = new DocumentContentReader(options with { Extraction = options.Extraction with { MaxFragments = 1 } },
            settings: TestDocumentLimits.Settings);
        var fragmentError = await Assert.ThrowsAsync<DocumentExtractionException>(() => reader.ReadAsync("glossary.txt", default));
        Assert.Equal(ExtractionErrorCode.LimitExceeded, Assert.Single(fragmentError.Errors).Code);

        var structured = options.Extraction with
        {
            Csv = new() { MaxBytes = 10000, MaxRows = 100, MaxColumns = 50, MaxCells = 1000 },
            MaxSpreadsheetSnapshotBytes = 1
        };
        reader = new DocumentContentReader(options with { Extraction = structured }, settings: TestDocumentLimits.Settings);
        var spreadsheetError = await Assert.ThrowsAsync<DocumentExtractionException>(() => reader.ReadAsync("density.csv", default));
        Assert.Equal(ExtractionErrorCode.LimitExceeded, Assert.Single(spreadsheetError.Errors).Code);
    }

    [Fact]
    public void ChunkBoundariesAndOverlapNeverSplitUnicodeSurrogatePairs()
    {
        const string text = "а😀б🙂в";
        Assert.Equal(new[] { "а", "😀", "б", "🙂", "в" }, DocumentTextSplitter.Split(text, 1, 0));
        var strict = new UTF8Encoding(false, true);
        foreach (var chunk in DocumentTextSplitter.Split(text, 3, 2))
            Assert.Equal(chunk, strict.GetString(strict.GetBytes(chunk)));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => DocumentTextSplitter.Split(text, 3, 2, cancellation.Token));
    }

    internal static DocumentExtractionOptions ArchiveLimits => new() { MaxArchiveEntries = 100, MaxArchiveUncompressedBytes = 10000000, MaxArchiveXmlDepth = 128 };

    internal static BackendOptions Options(string root) => BackendOptions.Read(new ConfigurationBuilder().Build(), root)
        with
    { Storage = new(root, root), Rag = new(16, 2, 1, 5, 1), Extraction = ArchiveLimits };

    [Theory]
    [InlineData("sampling.docx")]
    [InlineData("passport.pdf")]
    [InlineData("glossary.txt")]
    [InlineData("density.csv")]
    [InlineData("procedure.md")]
    public async Task CorpusFormatsUseCommonContractWithoutInventingCoordinates(string file)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        var extension = Path.GetExtension(file);
        var snapshot = await new DocumentContentReader(Options(root), settings: TestDocumentLimits.Settings).ReadAsync(file, default);
        Assert.NotNull(snapshot.Extraction);
        Assert.DoesNotContain("\r", snapshot.Text);
        Assert.NotEmpty(snapshot.Fragments);
        Assert.All(snapshot.Fragments, fragment => Assert.NotNull(fragment.Origin));
        if (extension == ".pdf") Assert.All(snapshot.Fragments, fragment => Assert.True(fragment.Page > 0));
        else Assert.All(snapshot.Fragments, fragment => Assert.Null(fragment.Page));
        if (extension is ".xlsx")
            Assert.Equal("MissingLocationMetadata", Assert.Single(snapshot.Extraction.Warnings).Code);
    }

    [Fact]
    public async Task MarkdownChunkingKeepsHierarchyAndStableIdsAndInvalidatesLegacyExtractionKey()
    {
        var directory = Directory.CreateTempSubdirectory("geo-ai-extraction-");
        try
        {
            const string text = "# Геология\n\n## Керн\nДлинное описание керна с подтверждениями для каждой пробы.";
            var bytes = Encoding.UTF8.GetBytes(text);
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "file.md"), bytes);
            var options = Options(directory.FullName);
            var reader = new DocumentContentReader(options, settings: TestDocumentLimits.Settings);
            var snapshot = await reader.ReadAsync("file.md", default);
            var body = snapshot.Fragments.Where(f => f.Origin!.Kind == "Text").ToArray();
            Assert.True(body.Length > 1);
            Assert.All(body, fragment =>
            {
                Assert.Equal(new[] { "Геология", "Керн" }, fragment.Origin!.SectionPath);
                Assert.Equal(2, fragment.Origin.SegmentOrdinal);
                Assert.Equal("Геология / Керн", fragment.Section);
            });
            var document = new Document(); snapshot.ApplyTo(document);
            var ids = document.Fragments.Select(f => f.Id).ToArray();
            (await reader.ReadAsync("file.md", default)).ApplyTo(document);
            Assert.Equal(ids, document.Fragments.Select(f => f.Id));
            Assert.NotNull(document.Extraction);
            var oldKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                snapshot.ContentHash + "\0catalog-fragments-v1\0" + options.Rag.ChunkSize + "\0" + options.Rag.Overlap + "\0" + text)));
            Assert.NotEqual(oldKey, snapshot.ExtractionKey);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task FullTableLocatorSurvivesChunkingAndSnapshotApplication()
    {
        var directory = Directory.CreateTempSubdirectory("geo-ai-extraction-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "file.txt"), "snapshot");
            var snapshot = await new DocumentContentReader(Options(directory.FullName), extractor: new TableExtractor(), settings: TestDocumentLimits.Settings).ReadAsync("file.txt", default);
            var document = new Document(); snapshot.ApplyTo(document);
            Assert.True(document.Fragments.Count > 1);
            Assert.All(document.Fragments, fragment =>
            {
                Assert.Equal(3, fragment.Page);
                var origin = Assert.IsType<DocumentFragmentOrigin>(fragment.Origin);
                Assert.Equal(0, origin.SegmentOrdinal); Assert.Equal("Table", origin.Kind);
                Assert.Equal(new[] { "Раздел", "Таблица" }, origin.SectionPath);
                Assert.Equal(new DocumentTableLocation("table-1", "Лист", 2, 4, 1, 3), origin.Table);
            });
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("density.csv", "2.65", 2, 2)]
    [InlineData("laboratory.xlsx", "17", 2, 3)]
    public async Task ExplicitSpreadsheetParserFlowsThroughReaderAndPreservesVersionedCoordinates(string file, string value, int row, int column)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        ISpreadsheetExtractor[] parsers = [
            new CsvSpreadsheetExtractor(new CsvExtractionOptions { MaxBytes = 1000000, MaxRows = 1000, MaxColumns = 100, MaxCells = 10000, Delimiter = ';' }),
            new XlsxSpreadsheetExtractor(new XlsxExtractionOptions { MaxBytes = 1000000, MaxUncompressedBytes = 10000000, MaxArchiveEntries = 100, MaxSheets = 20, MaxRows = 1000, MaxColumns = 100, MaxCells = 10000 })];
        var reader = new DocumentContentReader(Options(root), extractor: new DocumentTextExtractor(ArchiveLimits, spreadsheets: parsers), settings: TestDocumentLimits.Settings);
        var snapshot = await reader.ReadAsync(file, default);
        var fragment = Assert.Single(snapshot.Fragments, item => item.Text == value);
        var table = Assert.IsType<DocumentTableLocation>(fragment.Origin!.Table);
        Assert.Equal(row, table.StartRow);
        Assert.Equal(column, table.StartColumn);
        Assert.Equal(row, table.EndRow);
        Assert.Equal(column, table.EndColumn);
        var document = new Document { Id = Guid.NewGuid() };
        snapshot.ApplyTo(document);
        var saved = Assert.Single(document.Fragments, item => item.Text == value);
        Assert.Equal(table, saved.Origin!.Table);
        Assert.Equal(snapshot.ContentHash, saved.ContentHash);
        Assert.Equal(snapshot.ExtractionKey, saved.ExtractionKey);
        Assert.NotNull(snapshot.SpreadsheetData);
        Assert.Equal(snapshot.SpreadsheetData, document.SpreadsheetData);
        Assert.Contains(value, snapshot.SpreadsheetData);
        if (Path.GetExtension(file) == ".xlsx")
        {
            var error = await Assert.ThrowsAsync<DocumentExtractionException>(() => new DocumentContentReader(Options(root), settings: TestDocumentLimits.Settings).ReadAsync(file, default));
            Assert.Contains(error.Errors, item => item.Code == ExtractionErrorCode.ConfigurationMissing);
        }
        else
        {
            var legacy = await new DocumentContentReader(Options(root), settings: TestDocumentLimits.Settings).ReadAsync(file, default);
            Assert.NotEqual(legacy.ExtractionKey, snapshot.ExtractionKey);
        }
    }

    [Fact]
    public async Task ConfiguredSpreadsheetProcessingUsesExplicitLimitsAndLeavesOtherFilesCompatible()
    {
        var values = new Dictionary<string, string?>
        {
            ["DOCUMENT_SPREADSHEET_ENABLED"] = "true",
            ["DOCUMENT_ARCHIVE_MAX_ENTRIES"] = "100",
            ["DOCUMENT_ARCHIVE_MAX_UNCOMPRESSED_BYTES"] = "10000000",
            ["DOCUMENT_ARCHIVE_MAX_XML_DEPTH"] = "128",
            ["DOCUMENT_SPREADSHEET_MAX_BYTES"] = "1000000",
            ["DOCUMENT_SPREADSHEET_MAX_ROWS"] = "1000",
            ["DOCUMENT_SPREADSHEET_MAX_COLUMNS"] = "100",
            ["DOCUMENT_SPREADSHEET_MAX_CELLS"] = "10000",
            ["DOCUMENT_SPREADSHEET_MAX_UNCOMPRESSED_BYTES"] = "10000000",
            ["DOCUMENT_SPREADSHEET_MAX_ARCHIVE_ENTRIES"] = "100",
            ["DOCUMENT_SPREADSHEET_MAX_SHEETS"] = "20",
            ["DOCUMENT_CSV_DELIMITER"] = "semicolon"
        };
        var configured = DocumentExtractionOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        var options = Options(root) with { Extraction = configured };
        var reader = new DocumentContentReader(options, settings: TestDocumentLimits.Settings);
        var csv = await reader.ReadAsync("density.csv", default);
        var xlsx = await reader.ReadAsync("laboratory.xlsx", default);
        var text = await reader.ReadAsync("glossary.txt", default);
        Assert.NotNull(csv.SpreadsheetData);
        Assert.NotNull(xlsx.SpreadsheetData);
        Assert.Null(text.SpreadsheetData);
        Assert.Contains(csv.Fragments, item => item.Origin?.Table?.StartRow == 2);
        values.Remove("DOCUMENT_SPREADSHEET_MAX_BYTES");
        Assert.Throws<ApplicationConfigurationException>(() => DocumentExtractionOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build()));
    }

    [Fact]
    public async Task ConfiguredEncodingAndLimitsReachProductionReaderAndFailuresStayTypedAndSafe()
    {
        var directory = Directory.CreateTempSubdirectory("geo-ai-extraction-");
        try
        {
            var path = Path.Combine(directory.FullName, "file.md");
            await File.WriteAllBytesAsync(path, CodePagesEncodingProvider.Instance.GetEncoding(1251)!.GetBytes("# Геология\nКерн"));
            var options = Options(directory.FullName);
            var error = await Assert.ThrowsAsync<DocumentExtractionException>(() => new DocumentContentReader(options, settings: TestDocumentLimits.Settings).ReadAsync("file.md", default));
            Assert.Equal(ExtractionErrorCode.InvalidEncoding, Assert.Single(error.Errors).Code);
            Assert.DoesNotContain(directory.FullName, error.ToString());
            var legacy = await new DocumentContentReader(options with { Extraction = new(TextFileEncoding.Windows1251) }, settings: TestDocumentLimits.Settings).ReadAsync("file.md", default);
            Assert.Equal("LegacyEncodingUsed", Assert.Single(legacy.Extraction!.Warnings).Code);
            await File.WriteAllTextAsync(path, "# Раздел\nДлинный текст");
            foreach (var limit in new[] { new DocumentExtractionOptions(MaxCharacters: 2), new DocumentExtractionOptions(MaxSegments: 1) })
            {
                error = await Assert.ThrowsAsync<DocumentExtractionException>(() => new DocumentContentReader(options with { Extraction = limit }, settings: TestDocumentLimits.Settings).ReadAsync("file.md", default));
                Assert.Equal(ExtractionErrorCode.LimitExceeded, Assert.Single(error.Errors).Code);
            }
            error = await Assert.ThrowsAsync<DocumentExtractionException>(() => new DocumentContentReader(options, extractor: new TableExtractor(fail: true), settings: TestDocumentLimits.Settings).ReadAsync("file.md", default));
            Assert.Equal(ExtractionOutcome.Partial, error.Outcome);
            Assert.DoesNotContain("PRIVATE_TEXT", error.ToString());
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("DOCUMENT_TEXT_ENCODING", "guess-private-value")]
    [InlineData("DOCUMENT_EXTRACTION_MAX_CHARACTERS", "0")]
    [InlineData("DOCUMENT_EXTRACTION_MAX_SEGMENTS", "-1")]
    public void InvalidConfigurationDoesNotEchoValues(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        var error = Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(configuration, Path.GetTempPath()));
        Assert.Contains(key, error.Message);
        if (key == "DOCUMENT_TEXT_ENCODING") Assert.DoesNotContain(value, error.Message);
    }

    private sealed class TableExtractor(bool fail = false) : IDocumentTextExtractor
    {
        public string Version => "synthetic-table-v1";
        public bool Supports(string extension) => true;
        public Task<DocumentExtractionResult> ExtractAsync(ExtractionSource source, ReadOnlyMemory<byte> bytes, CancellationToken token) => Task.FromResult(
            new DocumentExtractionResult(source, Version, [new(0, "PRIVATE_TEXT длинная таблица с данными для нескольких фрагментов", ExtractionSegmentKind.Table,
                page: 3, sectionPath: ["Раздел", "Таблица"], table: new("table-1", "Лист", 2, 4, 1, 3))],
                errors: fail ? [new(ExtractionErrorCode.CorruptFile)] : []));
    }
}
