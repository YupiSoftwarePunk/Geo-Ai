using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class DocumentAccessTests
{
    [Fact]
    public void PdfFragmentsRetainRealPageNumbersWithoutGuessingSections()
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        builder.AddPage(200, 200).AddText("FIRST_PAGE", 12, new UglyToad.PdfPig.Core.PdfPoint(20, 100), font);
        builder.AddPage(200, 200).AddText("SECOND_PAGE", 12, new UglyToad.PdfPig.Core.PdfPoint(20, 100), font);
        var sections = DocumentLoader.ExtractSections(builder.Build(), ".pdf", default);
        Assert.Equal(new int?[] { 1, 2 }, sections.Select(section => section.Page));
        Assert.Contains("FIRST_PAGE", sections[0].Text);
        Assert.Contains("SECOND_PAGE", sections[1].Text);
        Assert.All(sections, section => Assert.Null(section.Section));
    }

    [Fact]
    public async Task PdfPageBudgetCountsBlankPagesBeforeExtractingText()
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        builder.AddPage(200, 200);
        builder.AddPage(200, 200);
        var source = new ExtractionSource("id", "file.pdf", "application/pdf", new string('a', 64));
        var result = await new DocumentTextExtractor(new() { MaxPdfPages = 1 }).ExtractAsync(source, builder.Build(), default);
        Assert.Equal(ExtractionErrorCode.LimitExceeded, Assert.Single(result.Errors).Code);
        Assert.Empty(result.Segments);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("/outside.txt")]
    [InlineData("C:/outside.txt")]
    [InlineData("folder/../outside.txt")]
    [InlineData("folder\\outside.txt")]
    [InlineData("folder//outside.txt")]
    [InlineData(".env")]
    public void UnsafePathsAreDeniedBeforeFilesystemAccess(string path) =>
        Assert.Throws<ResourceAccessDeniedException>(() => DocumentContentReader.ResolvePath("unused-root", path));

    [Fact]
    public async Task DocumentQueriesWithoutAnAuthorizationValidatorAlwaysFailClosed()
    {
        var options = BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath());
        var pipeline = new RagPipeline(options);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => pipeline.QueryDocumentsAsync("question", [new("unregistered.txt", "text")]));
    }

    [Fact]
    public void VectorScopeIncludesDocumentIdentityContentAndIndexConfiguration()
    {
        var options = BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath());
        var pipeline = new RagPipeline(options);
        var first = new SourceDocument("same.txt", "private content", Guid.NewGuid(), new string('a', 64));
        var second = first with { DocumentId = Guid.NewGuid() };
        Assert.NotEqual(pipeline.IndexKey(first), pipeline.IndexKey(second));
        Assert.NotEqual(pipeline.IndexKey(first), pipeline.IndexKey(first with { ContentHash = new string('b', 64) }));
        Assert.Equal(2, pipeline.ScopeFilter([first, second]).Should.Count);
        Assert.Throws<ResourceAccessDeniedException>(() => pipeline.ScopeFilter([]));
    }
}
