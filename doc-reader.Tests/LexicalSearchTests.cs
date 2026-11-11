using doc_reader.Application.Models;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class LexicalSearchTests
{
    [Fact]
    public async Task SearchesOnlySuppliedScopeAndRanksRussianTerms()
    {
        var search = new LexicalSearch(document => [new(document.Source, document.Text)], 2);
        SourceDocument[] allowed = [new("a.txt", "медная руда"), new("b.txt", "руда медная залежь"), new("c.txt", "вода")];
        var result = await search.SearchAsync("медная руда залежь", allowed, default);
        Assert.Equal(new[] { "b.txt", "a.txt" }, result.Select(item => item.Source));
        Assert.DoesNotContain(result, item => item.Source == "c.txt" || item.Source == "hidden.txt");
        Assert.Empty(await search.SearchAsync("неизвестныйтермин", allowed, default));
    }

    [Fact]
    public void RerankerIsStableOnTiesAndPreservesCandidates()
    {
        var search = new LexicalSearch(document => [new(document.Source, document.Text)], 3);
        SearchCandidate[] candidates = [new("one", "гранит"), new("two", "руда"), new("three", "руда")];
        Assert.Equal(new[] { "two", "three", "one" }, search.Rerank("руда", candidates, default).Select(item => item.Source));
    }

    [Theory]
    [InlineData("semantic", "none")]
    [InlineData("fulltext", "lexical")]
    [InlineData("hybrid", "none")]
    public void SearchConfigurationIsExplicit(string mode, string reranker)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["RAG_SEARCH_MODE"] = mode, ["RAG_RERANKER"] = reranker }).Build();
        var options = BackendOptions.Read(config, Path.GetTempPath());
        Assert.Equal(mode, options.Rag.SearchMode); Assert.Equal(reranker, options.Rag.Reranker);
    }

    [Fact]
    public void UnsupportedModeFailsWithoutExposingItsValue()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["RAG_SEARCH_MODE"] = "PRIVATE_VALUE" }).Build();
        var error = Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(config, Path.GetTempPath()));
        Assert.DoesNotContain("PRIVATE_VALUE", error.Message);
    }
}
