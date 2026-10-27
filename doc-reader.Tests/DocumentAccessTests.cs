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
