using doc_reader.Infrastructure.AI;
using doc_reader.Application.Exceptions;
using System.Net;
using System.Text;
using System.Text.Json;
using System.IO.Pipelines;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Health;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class BackendOptionsTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) => new ConfigurationBuilder()
        .AddInMemoryCollection(values.ToDictionary(value => value.Key, value => value.Value)).Build();
    private static string Root => Path.GetFullPath(Path.GetTempPath());

    [Fact]
    public void DefaultsPreservePrototypeSettings()
    {
        var options = BackendOptions.Read(Config(), Root);
        Assert.Equal("qwen3.5:4b", options.Model.ChatModel);
        Assert.False(options.Model.Think);
        Assert.Equal(4, options.Model.NumParallel);
        Assert.Equal(64, options.Model.MaxQueue);
        Assert.Equal("nomic-embed-text", options.Model.EmbeddingModel);
        Assert.Equal(4096, options.Model.ContextLength);
        Assert.Equal("-1m", options.Model.KeepAlive);
        Assert.Equal(Timeout.InfiniteTimeSpan, options.Model.RequestTimeout);
        Assert.Equal(new VectorOptions("documents", 768), options.Vector);
        Assert.Equal(new RagOptions(500, 50, 24, 5, 12), options.Rag);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "documents"), options.Storage.DocumentRoot);
        Assert.False(options.StartLocalServices);
    }

    [Fact]
    public void OverridesAreSharedWithHealthAndNotClamped()
    {
        var config = Config(("OLLAMA_URL", "http://localhost:21434/proxy"), ("QDRANT_HOST", "example.internal"),
            ("QDRANT_HTTP_PORT", "16333"), ("QDRANT_GRPC_PORT", "16334"), ("OLLAMA_CONTEXT_LENGTH", "8192"),
            ("QDRANT_COLLECTION", "test-v2"), ("EMBEDDING_DIMENSIONS", "1024"), ("DOCUMENT_ROOT", "library"),
            ("DataProtection:KeyPath", "keys"), ("RAG_CHUNK_SIZE", "1000"), ("RAG_CHUNK_OVERLAP", "100"),
            ("EMBEDDING_BATCH_SIZE", "8"), ("RAG_SEARCH_LIMIT", "7"), ("CHAT_HISTORY_MESSAGES", "20"));
        var options = BackendOptions.Read(config, Root);
        var health = HealthProbeOptions.FromConfiguration(config, options.Endpoints);
        Assert.Equal(options.Endpoints.OllamaHealth, health.OllamaEndpoint);
        Assert.Equal("/proxy/api/tags", health.OllamaEndpoint.AbsolutePath);
        Assert.Equal(16333, health.QdrantEndpoint.Port);
        Assert.Equal(16334, options.Endpoints.QdrantGrpcPort);
        Assert.Equal(8192, options.Model.ContextLength);
        Assert.Equal(new VectorOptions("test-v2", 1024), options.Vector);
        Assert.Equal(new RagOptions(1000, 100, 8, 7, 20), options.Rag);
        Assert.Equal(Path.Combine(Root, "library"), options.Storage.DocumentRoot);
        Assert.Equal(Path.Combine(Root, "keys"), options.Storage.KeyPath);
    }

    [Theory]
    [InlineData("OLLAMA_MODEL", "")]
    [InlineData("OLLAMA_MODEL", "SYNTHETIC_SECRET --flag")]
    [InlineData("OLLAMA_EMBEDDING_MODEL", " ")]
    [InlineData("OLLAMA_CONTEXT_LENGTH", "0")]
    [InlineData("OLLAMA_KEEP_ALIVE", "SYNTHETIC_SECRET")]
    [InlineData("OLLAMA_GPU_LAYERS", "-1")]
    [InlineData("OLLAMA_REQUEST_TIMEOUT_SECONDS", "")]
    [InlineData("OLLAMA_REQUEST_TIMEOUT_SECONDS", "0")]
    [InlineData("QDRANT_GRPC_PORT", "SYNTHETIC_SECRET")]
    [InlineData("QDRANT_GRPC_PORT", "65536")]
    [InlineData("QDRANT_COLLECTION", "SYNTHETIC_SECRET/invalid")]
    [InlineData("EMBEDDING_DIMENSIONS", "0")]
    [InlineData("EMBEDDING_BATCH_SIZE", "-1")]
    [InlineData("RAG_CHUNK_SIZE", "0")]
    [InlineData("RAG_CHUNK_OVERLAP", "500")]
    [InlineData("RAG_SEARCH_LIMIT", "0")]
    [InlineData("RAG_CONTEXT_BUDGET_TOKENS", "0")]
    [InlineData("DOCUMENT_VERSION_RETENTION_COUNT", "0")]
    [InlineData("QUEUE_WORKER_HEARTBEAT_TIMEOUT_SECONDS", "0")]
    [InlineData("QUEUE_WORKER_HEARTBEAT_TIMEOUT_SECONDS", "invalid")]
    [InlineData("DOCUMENT_VERSION_RETENTION_COUNT", "invalid")]
    [InlineData("RAG_CONTEXT_BUDGET_TOKENS", "SYNTHETIC_SECRET")]
    [InlineData("CHAT_HISTORY_MESSAGES", "0")]
    [InlineData("DOCUMENT_ROOT", " ")]
    [InlineData("DOCUMENT_ROOT", "SYNTHETIC_SECRET\0")]
    [InlineData("DataProtection:KeyPath", "SYNTHETIC_SECRET\0")]
    [InlineData("START_LOCAL_SERVICES", "SYNTHETIC_SECRET")]
    [InlineData("AUTH_REQUIRE_HTTPS", "SYNTHETIC_SECRET")]
    public void InvalidValuesAreRejectedWithoutBeingDisclosed(string key, string value)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(Config((key, value)), Root));
        Assert.Contains(key.Replace(":", "__"), error.Message);
        Assert.DoesNotContain("SYNTHETIC_SECRET", error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void DocumentContextBudgetIsOptionalAndConfigurable()
    {
        Assert.Null(BackendOptions.Read(Config(), Root).Rag.ContextBudgetTokens);
        Assert.Null(BackendOptions.Read(Config(("RAG_CONTEXT_BUDGET_TOKENS", "")), Root).Rag.ContextBudgetTokens);
        Assert.Equal(300, BackendOptions.Read(Config(("RAG_CONTEXT_BUDGET_TOKENS", "300")), Root).Rag.ContextBudgetTokens);
    }

    [Fact]
    public void LocalSupervisorCannotStartServicesForRemoteEndpoints()
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(
            Config(("START_LOCAL_SERVICES", "true"), ("OLLAMA_URL", "http://example.internal")), Root));
        Assert.Contains("OLLAMA_URL", error.Message); // Address policy now rejects this before supervisor startup.
        Assert.DoesNotContain("example.internal", error.Message);
    }

    [Fact]
    public void StorageFailureHidesPathAndSuccessfulPreparationLeavesNoProbeFile()
    {
        var directory = Path.Combine(Root, "geo-ai-options-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var options = BackendOptions.Read(Config(("DOCUMENT_ROOT", "docs"), ("DataProtection:KeyPath", "keys")), directory);
            options.Storage.Prepare();
            Assert.True(Directory.Exists(options.Storage.DocumentRoot));
            Assert.Empty(Directory.EnumerateFiles(options.Storage.KeyPath));
            var path = Path.Combine(directory, "SYNTHETIC_SECRET");
            File.WriteAllText(path, "test");
            var error = Assert.Throws<ApplicationConfigurationException>(() => new StorageOptions(path, options.Storage.KeyPath).Prepare());
            Assert.Contains("DOCUMENT_ROOT", error.Message);
            Assert.DoesNotContain("SYNTHETIC_SECRET", error.ToString());
            error = Assert.Throws<ApplicationConfigurationException>(() => new StorageOptions(options.Storage.DocumentRoot, path).Prepare());
            Assert.Contains("DataProtection__KeyPath", error.Message);
            Assert.DoesNotContain("SYNTHETIC_SECRET", error.ToString());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ConfiguredModelParametersReachOllamaRequest()
    {
        var options = BackendOptions.Read(Config(("OLLAMA_URL", "http://localhost:21434/proxy"),
            ("OLLAMA_MODEL", "custom/model:v2"), ("OLLAMA_CONTEXT_LENGTH", "8192"),
            ("OLLAMA_GPU_LAYERS", "0"), ("OLLAMA_KEEP_ALIVE", "30m")), Root);
        var handler = new StubHandler(async (request, token) =>
        {
            Assert.Equal(21434, request.RequestUri!.Port);
            Assert.Equal("/proxy/api/generate", request.RequestUri.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal("custom/model:v2", body.RootElement.GetProperty("model").GetString());
            Assert.Equal("30m", body.RootElement.GetProperty("keep_alive").GetString());
            Assert.Equal(8192, body.RootElement.GetProperty("options").GetProperty("num_ctx").GetInt32());
            Assert.Equal(0, body.RootElement.GetProperty("options").GetProperty("num_gpu").GetInt32());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"response\":\"configured\",\"done\":true}", Encoding.UTF8, "application/json")
            };
        });
        var pipeline = new RagPipeline(options, handler);
        Assert.Equal("configured", await pipeline.QueryModelAsync("test"));
    }

    [Fact]
    public async Task ConfiguredModelTimeoutCancelsPendingHttpRequest()
    {
        var options = BackendOptions.Read(Config(("OLLAMA_REQUEST_TIMEOUT_SECONDS", "1")), Root);
        var handler = new StubHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var pipeline = new RagPipeline(options, handler);
        var error = await Assert.ThrowsAsync<InferenceTimeoutException>(() => pipeline.QueryModelAsync("test").WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(InferenceTimeoutStage.Runtime, error.Stage);
    }

    [Fact]
    public async Task ConversationStreamsModelContentBeforeCompletion()
    {
        var options = BackendOptions.Read(Config(), Root);
        var upstream = new Pipe();
        var handler = new StubHandler(async (request, token) =>
        {
            Assert.Equal("/api/chat", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
            Assert.False(body.RootElement.GetProperty("think").GetBoolean());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(upstream.Reader.AsStream())
            };
        });
        var pipeline = new RagPipeline(options, handler);
        var chunks = new List<string>();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var answer = pipeline.AnswerInConversationAsync("hello", [], false, [], 2048, timeout.Token, onDelta: (delta, token) =>
        {
            chunks.Add(delta);
            received.TrySetResult();
            return Task.CompletedTask;
        });
        try
        {
            await upstream.Writer.WriteAsync(Encoding.UTF8.GetBytes(
                "{\"message\":{\"role\":\"assistant\",\"content\":\"При\"},\"done\":false}\n"));
            // The upstream model response is still open and the second token
            // has not been generated. Buffering the HTTP body would deadlock.
            await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(answer.IsCompleted);
            Assert.Equal(new[] { "При" }, chunks);
            await upstream.Writer.WriteAsync(Encoding.UTF8.GetBytes(
                "{\"message\":{\"role\":\"assistant\",\"content\":\"вет\"},\"done\":true}\n"));
        }
        finally { await upstream.Writer.CompleteAsync(); }
        var result = await answer.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "При", "вет" }, chunks);
        Assert.Equal("Привет", result.Answer);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("whitespace")]
    [InlineData("thinking-only")]
    [InlineData("truncated")]
    public async Task ConversationRejectsEmptyOrUnfinishedModelOutput(string scenario)
    {
        var content = scenario switch { "whitespace" => " \t\n", "truncated" => "partial", _ => "" };
        var payload = JsonSerializer.Serialize(new
        {
            message = new { role = "assistant", content, thinking = scenario == "thinking-only" ? "SYNTHETIC_REASONING" : "" },
            done = scenario != "truncated"
        });
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload + "\n", Encoding.UTF8, "application/x-ndjson")
        }));
        var pipeline = new RagPipeline(BackendOptions.Read(Config(), Root), handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.AnswerInConversationAsync("hello", [], false, []));
    }

    [Fact]
    public void ThinkingCanBeExplicitlyEnabledAndOtherModelsKeepTheirDefault()
    {
        Assert.True(BackendOptions.Read(Config(("OLLAMA_THINK", "true")), Root).Model.Think);
        Assert.Null(BackendOptions.Read(Config(("OLLAMA_MODEL", "other:latest")), Root).Model.Think);
        Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(Config(("OLLAMA_THINK", "invalid")), Root));
    }

    [Fact]
    public void ParallelSettingsReachManagedOllamaProcess()
    {
        var options = BackendOptions.Read(Config(("OLLAMA_NUM_PARALLEL", "6"), ("OLLAMA_MAX_QUEUE", "20")), Root);
        var environment = doc_reader.Infrastructure.Hosting.LocalDependencyManager.CreateOllamaEnvironment(options);
        Assert.Equal(6, options.Model.NumParallel);
        Assert.Equal(20, options.Model.MaxQueue);
        Assert.Equal("6", environment["OLLAMA_NUM_PARALLEL"]);
        Assert.Equal("20", environment["OLLAMA_MAX_QUEUE"]);
        Assert.Equal("http://localhost:11434", environment["OLLAMA_HOST"]);
    }

    [Fact]
    public void ManagedQwenUsesIndependentWorkersAndSupportedModelsUseParallelSlots()
    {
        var qwen = BackendOptions.Read(Config(("START_LOCAL_SERVICES", "true")), Root);
        Assert.Equal(2, qwen.Model.Workers);
        Assert.Equal("http://localhost:11435", doc_reader.Infrastructure.Hosting.LocalDependencyManager.CreateOllamaEnvironment(qwen, 1)["OLLAMA_HOST"]);
        Assert.Equal("1", doc_reader.Infrastructure.Hosting.LocalDependencyManager.CreateOllamaEnvironment(qwen)["OLLAMA_NUM_PARALLEL"]);
        var other = BackendOptions.Read(Config(("START_LOCAL_SERVICES", "true"), ("OLLAMA_MODEL", "other:latest")), Root);
        Assert.Equal(1, other.Model.Workers);
        Assert.Equal("4", doc_reader.Infrastructure.Hosting.LocalDependencyManager.CreateOllamaEnvironment(other)["OLLAMA_NUM_PARALLEL"]);
        Assert.Equal(1, BackendOptions.Read(Config(("START_LOCAL_SERVICES", "true"), ("OLLAMA_WORKERS", "1")), Root).Model.Workers);
    }

    [Theory]
    [InlineData("0", "true", "http://localhost:11434")]
    [InlineData("17", "true", "http://localhost:11434")]
    [InlineData("2", "false", "http://localhost:11434")]
    [InlineData("2", "true", "http://localhost:65535")]
    public void InvalidInferenceWorkerConfigurationIsRejected(string workers, string managed, string url)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(
            Config(("OLLAMA_WORKERS", workers), ("START_LOCAL_SERVICES", managed), ("OLLAMA_URL", url)), Root));
        Assert.Contains("OLLAMA_WORKERS", error.Message);
    }

    [Theory]
    [InlineData("OLLAMA_NUM_PARALLEL", "0")]
    [InlineData("OLLAMA_NUM_PARALLEL", "-1")]
    [InlineData("OLLAMA_NUM_PARALLEL", "invalid")]
    [InlineData("OLLAMA_MAX_QUEUE", "0")]
    [InlineData("OLLAMA_MAX_QUEUE", "-1")]
    [InlineData("OLLAMA_MAX_QUEUE", "invalid")]
    public void InvalidParallelSettingsAreRejected(string key, string value)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(Config((key, value)), Root));
        Assert.Contains(key, error.Message);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("whitespace")]
    [InlineData("truncated")]
    public async Task QueryRejectsBlankModelOutput(string scenario)
    {
        var payload = JsonSerializer.Serialize(new { response = scenario == "empty" ? "" : scenario == "truncated" ? "partial" : " \t\n", done = scenario != "truncated" });
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        }));
        var pipeline = new RagPipeline(BackendOptions.Read(Config(), Root), handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.QueryModelAsync("hello"));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
