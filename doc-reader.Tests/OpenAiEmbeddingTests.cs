using System.Net;
using System.Text;
using System.Text.Json;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class OpenAiEmbeddingTests
{
    [Fact]
    public async Task PreservesInputOrderWhenRuntimeReturnsOutOfOrderVectors()
    {
        using var handler = new Reply("""{"data":[{"index":1,"embedding":[2,3]},{"index":0,"embedding":[1,0]}]}""");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:8080/v1/") };
        var vectors = await new OpenAiEmbeddingClient(http, "model").EmbedAsync(["русский", "текст"], default);
        Assert.Equal(new float[] { 1, 0 }, vectors[0]);
        Assert.Equal(new float[] { 2, 3 }, vectors[1]);
        using var request = JsonDocument.Parse(handler.Body!);
        Assert.Equal("русский", request.RootElement.GetProperty("input")[0].GetString());
        Assert.Equal("model", request.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task DuplicateResponseIndexesAreRejected()
    {
        using var handler = new Reply("""{"data":[{"index":0,"embedding":[1]},{"index":0,"embedding":[2]}]}""");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:8080/v1/") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new OpenAiEmbeddingClient(http, "model").EmbedAsync(["a", "b"], default));
    }

    [Fact]
    public void GatewayRequiresCredentialsAndBoundsItsBatches()
    {
        var values = new Dictionary<string, string?> { ["EMBEDDING_PROVIDER"] = "openai", ["EMBEDDING_BASE_URL"] = "http://embedding:8080/v1/", ["EMBEDDING_MODEL"] = "geo-ai-embedding" };
        Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), Path.GetTempPath()));
        values["EMBEDDING_API_KEY"] = "test-only-token";
        var options = BackendOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), Path.GetTempPath());
        Assert.Equal(4, options.Rag.EmbeddingBatchSize);
        values["EMBEDDING_BATCH_SIZE"] = "5";
        Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), Path.GetTempPath()));
    }

    private sealed class Reply(string response) : HttpMessageHandler
    {
        internal string? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Body = await request.Content!.ReadAsStringAsync(token);
            return new(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
