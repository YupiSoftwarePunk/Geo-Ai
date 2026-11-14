using System.Net;
using System.Text;
using System.Text.Json;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Health;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class OpenAiTextGenerationClientTests
{
    private const string Good = """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"Здравствуйте"}}]}""";

    [Fact]
    public async Task StructuredChatRequestsJsonObject()
    {
        using var handler = new Handler();
        using var http = new HttpClient(handler) { BaseAddress = new("http://127.0.0.1:8000/v1/") };
        await new OpenAiTextGenerationClient(http, 4096).ChatAsync([new("user", "question")], new("model", 1024, JsonOutput: true), default);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("json_object", body.RootElement.GetProperty("response_format").GetProperty("type").GetString());
    }

    [Fact]
    public async Task StructuredChatPassesStrictSchema()
    {
        using var handler = new Handler();
        using var http = new HttpClient(handler) { BaseAddress = new("http://127.0.0.1:8000/v1/") };
        await new OpenAiTextGenerationClient(http, 4096).ChatAsync([new("user", "question")], new("model", 1024, JsonOutput: true, JsonSchema: ValidatedEvidenceAnswer.RelevanceSchema), default);
        using var body = JsonDocument.Parse(handler.Body!);
        var format = body.RootElement.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.True(format.GetProperty("json_schema").GetProperty("strict").GetBoolean());
        Assert.Equal("boolean", format.GetProperty("json_schema").GetProperty("schema").GetProperty("properties").GetProperty("supported").GetProperty("type").GetString());
    }
    private static IConfiguration Configuration(params (string Key, string? Value)[] changes)
    {
        var values = new Dictionary<string, string?>
        {
            ["INFERENCE_PROVIDER"] = "openai",
            ["INFERENCE_BASE_URL"] = "http://127.0.0.1:8000/v1/",
            ["INFERENCE_MODEL"] = "local-alias",
            ["INFERENCE_CONTEXT_LENGTH"] = "4096",
            ["INFERENCE_REQUEST_TIMEOUT_SECONDS"] = "10"
        };
        foreach (var (key, value) in changes) values[key] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
    [Fact]
    public async Task SerializesStandardChatParametersAndRussianHistory()
    {
        using var handler = new Handler(); using var http = new HttpClient(handler) { BaseAddress = new("http://127.0.0.1:8000/prefix/v1/") };
        var client = new OpenAiTextGenerationClient(http, 4096);
        Assert.Equal("Здравствуйте", await client.ChatAsync([new("system", "Правила"), new("user", "Привет")], new("another-model", 4096, 0.25, 64), default));
        Assert.Equal("/prefix/v1/chat/completions", handler.Path);
        using var body = JsonDocument.Parse(handler.Body!); var root = body.RootElement;
        Assert.Equal("another-model", root.GetProperty("model").GetString()); Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal(0.25, root.GetProperty("temperature").GetDouble()); Assert.Equal(64, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal("Правила", root.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal("Привет", root.GetProperty("messages")[1].GetProperty("content").GetString());
        foreach (var name in new[] { "options", "num_ctx", "keep_alive", "tools", "api_key" }) Assert.False(root.TryGetProperty(name, out _));
    }
    [Fact]
    public async Task OpenAiGenerationUsesSelectedTransportAndChecksAccess()
    {
        var options = BackendOptions.Read(Configuration(), Directory.GetCurrentDirectory()); using var handler = new Handler();
        var pipeline = new RagPipeline(options, handler, new AllowedScope()); var checks = 0;
        Assert.Equal("Здравствуйте", await pipeline.QueryModelAsync("Привет", validateAccess: _ => { checks++; return Task.CompletedTask; }));
        Assert.Equal(2, checks); Assert.Equal(1, handler.Calls); Assert.Equal("/v1/chat/completions", handler.Path);
        var health = HealthProbeOptions.FromConfiguration(Configuration()); Assert.Equal("inference", health.InferenceName);
        Assert.Equal("http://127.0.0.1:8000/v1/models", health.OllamaEndpoint.AbsoluteUri);
    }
    [Theory]
    [InlineData(302)]
    [InlineData(401)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task UpstreamErrorsNeverExposeProviderBodies(int status)
    {
        using var handler = new Handler { Status = (HttpStatusCode)status, Response = "PROVIDER_SECRET" };
        using var http = new HttpClient(handler) { BaseAddress = new("http://127.0.0.1/v1/") };
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new OpenAiTextGenerationClient(http, 4096).GenerateAsync("Привет", new("model", 4096), default));
        Assert.Equal((HttpStatusCode)status, error.StatusCode); Assert.DoesNotContain("PROVIDER_SECRET", error.ToString()); Assert.Null(error.InnerException);
    }
    [Theory]
    [InlineData("PROVIDER_SECRET")]
    [InlineData("{\"choices\":[]}")]
    [InlineData("{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"role\":\"assistant\",\"content\":\"partial\"}}]}")]
    [InlineData("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"\"}}]}")]
    [InlineData("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"answer\",\"tool_calls\":[{}]}}]}")]
    [InlineData("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"answer\",\"tool_calls\":{}}}]}")]
    [InlineData("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"answer\",\"function_call\":{\"name\":\"calculator\",\"arguments\":\"{}\"}}}]}")]
    [InlineData("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"answer\",\"tool_calls\":[{\"function\":{\"name\":\"execute_command\",\"arguments\":\"not-json\"}}]}}]}")]
    public async Task RejectsMalformedEmptyPartialOrToolResponses(string response)
    {
        using var handler = new Handler { Response = response }; using var http = new HttpClient(handler) { BaseAddress = new("http://127.0.0.1/v1/") };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new OpenAiTextGenerationClient(http, 4096).GenerateAsync("Привет", new("model", 4096), default));
        Assert.DoesNotContain("PROVIDER_SECRET", error.ToString()); Assert.Null(error.InnerException);
    }
    [Theory]
    [InlineData("calculator", "{\"unexpected\":true}")]
    [InlineData("execute_command", "{\"command\":\"whoami\"}")]
    [InlineData("send_document", "{}")]
    [InlineData("change_plc", "{}")]
    [InlineData("make_payment", "{}")]
    public async Task RejectsToolCallsBeforeReturningAnyModelContent(string name, string arguments)
    {
        var response = JsonSerializer.Serialize(new
        {
            choices = new[] { new { finish_reason = "stop", message = new
        {
            role = "assistant", content = "unsafe model content", tool_calls = new[] { new { function = new { name, arguments } } }
        } } }
        });
        using var handler = new Handler { Response = response };
        using var http = new HttpClient(handler) { BaseAddress = new("http://127.0.0.1/v1/") };
        var deltas = new List<string>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new OpenAiTextGenerationClient(http, 4096).ChatAsync(
            [new("user", "question")], new("model", 4096), default,
            (delta, _) => { deltas.Add(delta); return Task.CompletedTask; }));
        Assert.Empty(deltas);
    }
    [Fact]
    public async Task CancellationReleasesRequestAndNextCallSucceeds()
    {
        using var handler = new Handler { BlockFirst = true }; using var http = new HttpClient(handler) { BaseAddress = new("http://127.0.0.1/v1/") };
        var client = new OpenAiTextGenerationClient(http, 4096); using var cancellation = new CancellationTokenSource();
        var pending = client.GenerateAsync("Привет", new("model", 4096), cancellation.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10)); cancellation.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal("Здравствуйте", await client.GenerateAsync("Привет", new("model", 4096), default));
    }
    [Fact]
    public async Task UnsupportedContextIsRejectedBeforeHttp()
    {
        using var handler = new Handler(); using var http = new HttpClient(handler) { BaseAddress = new("http://127.0.0.1/v1/") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new OpenAiTextGenerationClient(http, 4096).GenerateAsync("test", new("model", 8192), default)); Assert.Equal(0, handler.Calls);
    }
    [Theory]
    [InlineData("INFERENCE_PROVIDER", "PROVIDER_SECRET")]
    [InlineData("INFERENCE_BASE_URL", "https://example.com/PROVIDER_SECRET")]
    [InlineData("INFERENCE_BASE_URL", "http://PROVIDER_SECRET@127.0.0.1/v1/")]
    [InlineData("INFERENCE_BASE_URL", "http://127.0.0.1/v1/?key=PROVIDER_SECRET")]
    [InlineData("INFERENCE_MODEL", null)]
    [InlineData("INFERENCE_CONTEXT_LENGTH", null)]
    [InlineData("INFERENCE_CONTEXT_LENGTH", "0")]
    [InlineData("INFERENCE_REQUEST_TIMEOUT_SECONDS", null)]
    [InlineData("INFERENCE_REQUEST_TIMEOUT_SECONDS", "infinite")]
    [InlineData("START_LOCAL_SERVICES", "true")]
    public void ConfigurationFailsSafely(string key, string? value)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(Configuration((key, value)), Directory.GetCurrentDirectory()));
        Assert.DoesNotContain("PROVIDER_SECRET", error.Message);
    }
    [Fact]
    public async Task RevocationDuringOpenAiCallPreventsReturningAnswer()
    {
        var allowed = true; using var handler = new Handler { OnSend = () => allowed = false };
        var pipeline = new RagPipeline(BackendOptions.Read(Configuration(), Directory.GetCurrentDirectory()), handler);
        await Assert.ThrowsAsync<doc_reader.Application.Exceptions.ResourceAccessDeniedException>(() => pipeline.QueryModelAsync("private question",
            validateAccess: _ => allowed ? Task.CompletedTask : throw new doc_reader.Application.Exceptions.ResourceAccessDeniedException()));
        Assert.Equal(1, handler.Calls);
    }
    private sealed class AllowedScope : doc_reader.Application.Contracts.IDocumentScopeValidator
    {
        public Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class Handler : HttpMessageHandler
    {
        internal HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        internal string Response { get; init; } = Good;
        internal bool BlockFirst { get; init; }
        internal Action? OnSend { get; init; }
        internal int Calls { get; private set; }
        internal string? Body { get; private set; }
        internal string? Path { get; private set; }
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++; Path = request.RequestUri!.AbsolutePath; Body = await request.Content!.ReadAsStringAsync(token);
            Started.TrySetResult(); if (BlockFirst && Calls == 1) await Task.Delay(Timeout.InfiniteTimeSpan, token);
            OnSend?.Invoke();
            return new(Status) { Content = new StringContent(Response, Encoding.UTF8, "application/json") };
        }
    }
}
