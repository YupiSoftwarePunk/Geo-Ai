using System.IO.Compression;
using System.Text;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class DocumentArchiveGuardTests
{
    private static byte[] Archive(params string[] entries)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            for (var index = 0; index < entries.Length; index++)
            {
                using var writer = new StreamWriter(zip.CreateEntry($"part{index}.xml").Open(), Encoding.UTF8);
                writer.Write(entries[index]);
            }
        return output.ToArray();
    }
    private static ExtractionSource Source(string name) => new("id", name, "application/octet-stream", new string('a', 64));
    private static DocumentExtractionOptions Limits(int depth = 10) => new()
    { MaxArchiveEntries = 5, MaxArchiveUncompressedBytes = 10000, MaxArchiveXmlDepth = depth };

    [Fact]
    public async Task ArchiveGuardAcceptsArraySliceWithoutReadingBytesOutsideIt()
    {
        var archive = Archive("<a/>");
        var padded = new byte[archive.Length + 8];
        archive.CopyTo(padded, 4);
        Assert.True(await DocumentArchiveGuard.WithinLimitsAsync(padded.AsMemory(4, archive.Length), 5, 10000, 10, default));
    }

    [Fact]
    public async Task ArchiveChecksActualPartBytesAndCountsElementsAcrossParts()
    {
        const string xml = "<a><b/></a>";
        var archive = Archive(xml, "<c/>");
        var partBytes = Encoding.UTF8.GetPreamble().Length + Encoding.UTF8.GetByteCount(xml);
        Assert.True(await DocumentArchiveGuard.WithinLimitsAsync(archive, 5, 1000, 10, default, partBytes, 3));
        Assert.False(await DocumentArchiveGuard.WithinLimitsAsync(archive, 5, 1000, 10, default, partBytes - 1, 3));
        Assert.False(await DocumentArchiveGuard.WithinLimitsAsync(archive, 5, 1000, 10, default, partBytes, 2));
    }

    [Fact]
    public async Task RtfDepthIncludesIgnoredGroups()
    {
        var bytes = Encoding.UTF8.GetBytes(@"{\rtf1{\pict{{payload}}}text}");
        var source = Source("file.rtf");
        var accepted = await new DocumentTextExtractor(new() { MaxRtfDepth = 4 }).ExtractAsync(source, bytes, default);
        Assert.Equal("text", Assert.Single(accepted.Segments).Text);
        var rejected = await new DocumentTextExtractor(new() { MaxRtfDepth = 3 }).ExtractAsync(source, bytes, default);
        Assert.Contains(rejected.Errors, error => error.Code == ExtractionErrorCode.LimitExceeded);
        Assert.Empty(rejected.Segments);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("not-an-integer")]
    public void InvalidPdfStackLimitIsRejected(string value)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["DOCUMENT_PDF_MAX_STACK_DEPTH"] = value }).Build();
        Assert.Throws<ApplicationConfigurationException>(() => DocumentExtractionOptions.Read(config));
    }

    [Fact]
    public void PdfStackLimitIsOptionalAndPreservesConfiguredValue()
    {
        Assert.Null(DocumentExtractionOptions.Read(new ConfigurationBuilder().Build()).MaxPdfStackDepth);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["DOCUMENT_PDF_MAX_STACK_DEPTH"] = "100" }).Build();
        Assert.Equal(100, DocumentExtractionOptions.Read(config).MaxPdfStackDepth);
    }

    [Theory]
    [InlineData("file.docx")]
    [InlineData("file.xlsx")]
    [InlineData("file.pptx")]
    public async Task MissingArchiveLimitsRejectsBeforeParsing(string name)
    {
        var result = await new DocumentTextExtractor().ExtractAsync(Source(name), Archive("<a/>"), default);
        Assert.Contains(result.Errors, error => error.Code == ExtractionErrorCode.ConfigurationMissing);
        Assert.Empty(result.Segments);
    }

    [Theory]
    [InlineData("file.pdf")]
    [InlineData("file.docx")]
    [InlineData("file.xlsx")]
    [InlineData("file.pptx")]
    public async Task IsolationRequiredRejectsBeforeInvokingAnyInProcessParser(string name)
    {
        var result = await new DocumentTextExtractor(Limits() with { RequireIsolatedPdfAndOffice = true })
            .ExtractAsync(Source(name), new byte[] { 1, 2, 3 }, default);
        Assert.Equal(ExtractionErrorCode.ConfigurationMissing, Assert.Single(result.Errors).Code);
        Assert.Empty(result.Segments);
    }

    [Fact]
    public async Task ExcessXmlDepthAndArchiveEntriesAreRejected()
    {
        var deep = await new DocumentTextExtractor(Limits(1)).ExtractAsync(Source("file.docx"), Archive("<a><b><c/></b></a>"), default);
        Assert.Contains(deep.Errors, error => error.Code == ExtractionErrorCode.LimitExceeded);
        var many = await new DocumentTextExtractor(Limits()).ExtractAsync(Source("file.pptx"), Archive("<a/>", "<a/>", "<a/>", "<a/>", "<a/>", "<a/>"), default);
        Assert.Contains(many.Errors, error => error.Code == ExtractionErrorCode.LimitExceeded);
    }

    [Fact]
    public async Task XlsxRequiresBoundedSpreadsheetConfigurationEvenWhenArchiveLimitsAreSet()
    {
        var result = await new DocumentTextExtractor(Limits()).ExtractAsync(Source("file.xlsx"), Archive("<a/>"), default);
        Assert.Contains(result.Errors, error => error.Code == ExtractionErrorCode.ConfigurationMissing);
        Assert.Empty(result.Segments);
    }

    [Fact]
    public async Task DtdIsRejectedBeforeOfficeParser()
    {
        var xml = "<!DOCTYPE a [<!ENTITY x 'secret'>]><a>&x;</a>";
        var result = await new DocumentTextExtractor(Limits()).ExtractAsync(Source("file.xlsx"), Archive(xml), default);
        Assert.Contains(result.Errors, error => error.Code == ExtractionErrorCode.CorruptFile);
    }

    [Fact]
    public void ArchiveLimitsMustBeConfiguredTogether()
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["DOCUMENT_ARCHIVE_MAX_ENTRIES"] = "5", ["DOCUMENT_ARCHIVE_MAX_UNCOMPRESSED_BYTES"] = "1000" }).Build();
        Assert.Throws<ApplicationConfigurationException>(() => DocumentExtractionOptions.Read(settings));
    }

    [Fact]
    public void ArchiveByteLimitSupportsLongValues()
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DOCUMENT_ARCHIVE_MAX_ENTRIES"] = "5",
            ["DOCUMENT_ARCHIVE_MAX_UNCOMPRESSED_BYTES"] = "2147483648",
            ["DOCUMENT_ARCHIVE_MAX_XML_DEPTH"] = "10"
        }).Build();
        Assert.Equal(2147483648L, DocumentExtractionOptions.Read(settings).MaxArchiveUncompressedBytes);
    }

    [Theory]
    [InlineData("file.docx")]
    [InlineData("file.xlsx")]
    [InlineData("file.pptx")]
    public async Task RejectsOversizedArchiveBeforeOfficeParser(string name)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("large.xml", CompressionLevel.Optimal).Open(), Encoding.UTF8))
            writer.Write(new string('a', 4096));
        var source = new ExtractionSource("id", name, "application/octet-stream", new string('a', 64));
        var extractor = new DocumentTextExtractor(new DocumentExtractionOptions { MaxArchiveEntries = 5, MaxArchiveUncompressedBytes = 100, MaxArchiveXmlDepth = 10 });
        var result = await extractor.ExtractAsync(source, output.ToArray(), default);
        Assert.Contains(result.Errors, error => error.Code == ExtractionErrorCode.LimitExceeded);
        Assert.Empty(result.Segments);
    }
}
