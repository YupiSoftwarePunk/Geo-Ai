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

    internal static BackendOptions Options(string root) => BackendOptions.Read(new ConfigurationBuilder().Build(), root)
        with
    { Storage = new(root, root), Rag = new(16, 2, 1, 5, 1) };

    [Theory]
    [InlineData("sampling.docx")]
    [InlineData("laboratory.xlsx")]
    [InlineData("passport.pdf")]
    [InlineData("glossary.txt")]
    [InlineData("density.csv")]
    [InlineData("procedure.md")]
    public async Task CorpusFormatsUseCommonContractWithoutInventingCoordinates(string file)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        var extension = Path.GetExtension(file);
        var snapshot = await new DocumentContentReader(Options(root)).ReadAsync(file, default);
        Assert.NotNull(snapshot.Extraction);
        Assert.DoesNotContain("\r", snapshot.Text);
        Assert.NotEmpty(snapshot.Fragments);
        Assert.All(snapshot.Fragments, fragment => Assert.NotNull(fragment.Origin));
        if (extension == ".pdf") Assert.All(snapshot.Fragments, fragment => Assert.True(fragment.Page > 0));
        else Assert.All(snapshot.Fragments, fragment => Assert.Null(fragment.Page));
        if (extension is ".docx" or ".xlsx")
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
            var reader = new DocumentContentReader(options);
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
            var snapshot = await new DocumentContentReader(Options(directory.FullName), extractor: new TableExtractor()).ReadAsync("file.txt", default);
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

    [Fact]
    public async Task ConfiguredEncodingAndLimitsReachProductionReaderAndFailuresStayTypedAndSafe()
    {
        var directory = Directory.CreateTempSubdirectory("geo-ai-extraction-");
        try
        {
            var path = Path.Combine(directory.FullName, "file.md");
            await File.WriteAllBytesAsync(path, CodePagesEncodingProvider.Instance.GetEncoding(1251)!.GetBytes("# Геология\nКерн"));
            var options = Options(directory.FullName);
            var error = await Assert.ThrowsAsync<DocumentExtractionException>(() => new DocumentContentReader(options).ReadAsync("file.md", default));
            Assert.Equal(ExtractionErrorCode.InvalidEncoding, Assert.Single(error.Errors).Code);
            Assert.DoesNotContain(directory.FullName, error.ToString());
            var legacy = await new DocumentContentReader(options with { Extraction = new(TextFileEncoding.Windows1251) }).ReadAsync("file.md", default);
            Assert.Equal("LegacyEncodingUsed", Assert.Single(legacy.Extraction!.Warnings).Code);
            await File.WriteAllTextAsync(path, "# Раздел\nДлинный текст");
            foreach (var limit in new[] { new DocumentExtractionOptions(MaxCharacters: 2), new DocumentExtractionOptions(MaxSegments: 1) })
            {
                error = await Assert.ThrowsAsync<DocumentExtractionException>(() => new DocumentContentReader(options with { Extraction = limit }).ReadAsync("file.md", default));
                Assert.Equal(ExtractionErrorCode.LimitExceeded, Assert.Single(error.Errors).Code);
            }
            error = await Assert.ThrowsAsync<DocumentExtractionException>(() => new DocumentContentReader(options, extractor: new TableExtractor(fail: true)).ReadAsync("file.md", default));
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
