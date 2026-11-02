using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class InferenceErrorHttpTests
{
    private const string Secret = "SYNTHETIC_INFERENCE_SECRET";
    private const string Body = """{"prompt":"Привет","useDocuments":false}""";
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Exception Failure(string kind) => kind switch
    {
        "overload" => new InferenceOverloadedException(),
        "queue" => new InferenceTimeoutException(InferenceTimeoutStage.Queue),
        "deadline" => new InferenceTimeoutException(InferenceTimeoutStage.Request),
        "timeout" => new InferenceTimeoutException(InferenceTimeoutStage.Runtime),
        "upstream-busy" => new HttpRequestException(Secret, null, HttpStatusCode.TooManyRequests),
        "unavailable" => new HttpRequestException(Secret, new IOException(Secret), HttpStatusCode.Unauthorized),
        _ => new InvalidOperationException(Secret)
    };
    private static string Code(string kind, string channel) => kind switch
    {
        "overload" or "upstream-busy" => "inference_overloaded",
        "queue" => "inference_queue_timeout",
        "deadline" => "inference_deadline_exceeded",
        "timeout" => "inference_timeout",
        "unavailable" => "inference_unavailable",
        _ => channel == "query" ? "query_failed" : "chat_generation_failed"
    };
    public static IEnumerable<object[]> Cases => from channel in new[] { "query", "chat", "stream", "agent" }
                                                 from kind in new[] { "overload", "queue", "deadline", "timeout", "unavailable", "upstream-busy", "unknown" }
                                                 select new object[] { channel, kind };

    [Theory, MemberData(nameof(Cases))]
    public async Task FullErrorsHaveStableCodesAndHideSecretsInBodyAndLogs(string channel, string kind)
    {
        var generator = new Script { Error = Failure(kind) };
        var store = new AgentStore();
        var logs = new Logs();
        await using var host = await Start(generator, store, logs: logs);
        await host.LoginAsync("user");
        var path = await Path(host, store, channel);
        if (channel == "stream") host.Client.DefaultRequestHeaders.Accept.ParseAdd("application/x-ndjson");
        using var response = await host.SendAsync(HttpMethod.Post, path, Body);
        await AssertError(response, Code(kind, channel), host.RequestId);
        Assert.DoesNotContain(Secret, string.Join("\n", logs.Messages));
        if (channel != "query")
        {
            var message = Assert.Single(channel == "agent" ? store.Messages : host.State.Messages, m => m.Role == ChatMessageRole.Assistant);
            Assert.Equal(ChatMessageStatus.Failed, message.Status);
            Assert.Empty(message.Content);
            Assert.DoesNotContain(Secret, message.Error ?? "");
        }
    }

    [Theory]
    [InlineData("deadline")]
    [InlineData("timeout")]
    [InlineData("unavailable")]
    [InlineData("overload")]
    public async Task StartedStreamEndsWithErrorAndNeverCompleted(string kind)
    {
        var generator = new Script { Error = Failure(kind), EmitPrefix = true };
        var logs = new Logs();
        await using var host = await Start(generator, new AgentStore(), logs: logs);
        await host.LoginAsync("user");
        var chat = await host.CreateChatAsync();
        using var request = await Request(host, $"/api/chats/{chat.Id}/messages", streaming: true);
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
        var text = await response.Content.ReadAsStringAsync();
        var events = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        Assert.Equal(new[] { "delta", "error" }, events.Select(e => e.GetProperty("type").GetString()));
        var error = events[1].GetProperty("error");
        Assert.Equal(Code(kind, "stream"), error.GetProperty("code").GetString());
        Assert.Equal(503, error.GetProperty("status").GetInt32());
        Assert.Equal(host.RequestId, error.GetProperty("requestId").GetString());
        Assert.DoesNotContain(Secret, text);
        Assert.DoesNotContain(Secret, string.Join("\n", logs.Messages));
        var stored = Assert.Single(host.State.Messages, m => m.Role == ChatMessageRole.Assistant);
        Assert.Equal(ChatMessageStatus.Failed, stored.Status);
        Assert.Equal("часть ответа", stored.Content); // Existing interrupted-stream contract; never a completed reply.
    }

    [Theory]
    [InlineData("query", false)]
    [InlineData("chat", false)]
    [InlineData("agent", false)]
    [InlineData("query", true)]
    [InlineData("chat", true)]
    [InlineData("agent", true)]
    public async Task ActualAdmissionFailureNeverStartsGeneratorOrCreatesMessages(string channel, bool wait)
    {
        var clock = new ManualInferenceClock();
        using var executor = new InferenceExecutor(new(1, wait ? 1 : 0, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)), clock);
        var generator = new Script();
        var store = new AgentStore();
        await using var host = await Start(generator, store, executor);
        await host.LoginAsync("user");
        var path = await Path(host, store, channel);
        var release = Signal();
        var occupying = executor.ExecuteAsync(async token => { await release.Task.WaitAsync(token); return true; }, default);
        try
        {
            var pending = host.SendAsync(HttpMethod.Post, path, Body);
            if (wait)
            {
                await Until(() => executor.QueuedRequests == 1);
                clock.Advance(TimeSpan.FromSeconds(3));
            }
            using var response = await pending;
            await AssertError(response, wait ? "inference_queue_timeout" : "inference_overloaded", host.RequestId);
            Assert.Equal(0, generator.Calls);
            Assert.Empty(host.State.Messages);
            Assert.Empty(store.Messages);
        }
        finally { release.TrySetResult(); await occupying; }
    }

    [Theory]
    [InlineData("query")]
    [InlineData("chat")]
    [InlineData("agent")]
    [InlineData("stream")]
    public async Task ActualDeadlineReturnsFinalErrorAndClearsPendingState(string channel)
    {
        var clock = new ManualInferenceClock();
        using var executor = new InferenceExecutor(new(1, 1, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)), clock);
        var generator = new Script { Block = true, EmitPrefix = channel == "stream" };
        var store = new AgentStore();
        await using var host = await Start(generator, store, executor);
        await host.LoginAsync("user");
        var path = await Path(host, store, channel);
        using var request = await Request(host, path, channel == "stream");
        var pending = host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        await generator.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(11));
        using var response = await pending;
        if (channel == "stream")
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.Contains("inference_deadline_exceeded", text);
            Assert.DoesNotContain("completed", text);
        }
        else await AssertError(response, "inference_deadline_exceeded", host.RequestId);
        Assert.DoesNotContain(host.State.Messages.Concat(store.Messages), m => m.Status == ChatMessageStatus.Pending);
        if (channel != "query") Assert.Equal(ChatMessageStatus.Failed, (channel == "agent" ? store.Messages : host.State.Messages).Last().Status);
        Assert.Equal(1, await executor.ExecuteAsync(_ => Task.FromResult(1), default));
    }

    private static Task<Host> Start(Script generator, AgentStore store, IInferenceExecutor? executor = null, ILoggerProvider? logs = null) =>
        Host.StartAsync(failGeneration: false, logProvider: logs, configureServices: services =>
        {
            services.AddSingleton<IAnswerGenerator>(generator);
            services.AddSingleton<IAgentAnswerGenerator>(generator);
            services.AddSingleton<IAgentMessageStore>(store);
            services.AddSingleton<IAgentDocumentLibrary, EmptyAgentDocuments>();
            if (executor is not null) services.AddSingleton(executor);
        });

    [Theory]
    [InlineData("query")]
    [InlineData("chat")]
    [InlineData("agent")]
    public async Task ClientAbortIsNotReportedAsInferenceTimeout(string channel)
    {
        using var executor = new InferenceExecutor(InferenceRequestLimits.Default);
        var generator = new Script { Block = true };
        var store = new AgentStore();
        var logs = new Logs();
        await using var host = await Start(generator, store, executor, logs);
        await host.LoginAsync("user");
        var path = await Path(host, store, channel);
        using var request = await Request(host, path, false);
        using var cancellation = new CancellationTokenSource();
        var pending = host.Client.SendAsync(request, cancellation.Token);
        await generator.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await Until(() => !host.State.Messages.Concat(store.Messages).Any(message => message.Status == ChatMessageStatus.Pending));
        Assert.DoesNotContain("InferenceTimeoutException", string.Join("\n", logs.Messages));
        Assert.Equal(1, await executor.ExecuteAsync(_ => Task.FromResult(1), default));
    }

    [Fact]
    public async Task PublishedExamplesMatchErrorSchemaForAllGenerationRoutes()
    {
        await using var host = await Host.StartAsync();
        var document = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        foreach (var route in new[] { "/query", "/api/chats/{chatId}/messages", "/api/agent-chats/{chatId}/messages" })
        {
            var media = document["paths"]![route]!["post"]!["responses"]!["503"]!["content"]!["application/problem+json"]!;
            var schema = HttpContractSchema.BuildSchema(document, media["schema"]!);
            var examples = media["examples"]!.AsObject();
            Assert.Equal(new[] { "inference_deadline_exceeded", "inference_overloaded", "inference_queue_timeout", "inference_timeout", "inference_unavailable" }, examples.Select(e => e.Key).Order());
            foreach (var example in examples)
            {
                var body = example.Value!["value"]!;
                Assert.Equal(example.Key, body["code"]!.GetValue<string>());
                Assert.True(HttpContractSchema.IsValid(schema, body));
            }
        }
    }

    private static async Task<string> Path(Host host, AgentStore store, string channel) => channel switch
    {
        "query" => "/query",
        "agent" => $"/api/agent-chats/{store.Conversation.Chat.Id}/messages",
        _ => $"/api/chats/{(await host.CreateChatAsync()).Id}/messages"
    };
    private static async Task<HttpRequestMessage> Request(Host host, string path, bool streaming)
    {
        using var csrf = await host.SendAsync(HttpMethod.Get, "/api/auth/csrf");
        var token = await csrf.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
        request.Headers.Add("Cookie", host.CookieHeader);
        request.Headers.Add("X-CSRF-TOKEN", token!.Token);
        request.Headers.Add("X-Request-ID", host.RequestId);
        if (streaming) request.Headers.Accept.ParseAdd("application/x-ndjson");
        return request;
    }
    private static async Task AssertError(HttpResponseMessage response, string code, string requestId)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Secret, text);
        Assert.DoesNotContain("stackTrace", text);
        var error = JsonSerializer.Deserialize<ApiErrorResponse>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(code, error.Code);
        Assert.Equal(503, error.Status);
        Assert.Equal("urn:doc-reader:error:" + code, error.Type);
        Assert.Equal(requestId, error.RequestId);
        Assert.Equal(requestId, response.Headers.GetValues("X-Request-ID").Single());
        Assert.False(response.Headers.Contains("Retry-After"));
    }
    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
    private sealed class Script : IAnswerGenerator, IAgentAnswerGenerator
    {
        internal Exception? Error;
        internal bool Block, EmitPrefix;
        internal int Calls;
        internal TaskCompletionSource Entered { get; } = Signal();
        private async Task<string> Run(CancellationToken token, Func<string, CancellationToken, Task>? delta = null)
        {
            Interlocked.Increment(ref Calls);
            if (EmitPrefix && delta is not null) await delta("часть ответа", token);
            Entered.TrySetResult();
            if (Block) await Task.Delay(Timeout.Infinite, token);
            if (Error is not null) throw Error;
            return "answer";
        }
        public Task<string> QueryModelAsync(string prompt, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null) => Run(cancellationToken);
        public Task<string> QueryDocumentsAsync(string prompt, IReadOnlyList<SourceDocument> documents, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null) => Run(cancellationToken);
        public async Task<ChatAnswer> AnswerInConversationAsync(string prompt, IReadOnlyList<ConversationTurn> history, bool useDocuments, IReadOnlyList<SourceDocument> documents, int? contextTokens = null,
            CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null, Func<string, CancellationToken, Task>? onDelta = null) => new(await Run(cancellationToken, onDelta), false, 0, []);
        public async Task<ChatAnswer> AnswerForAgentAsync(AgentGenerationSettings settings, string prompt, IReadOnlyList<ConversationTurn> history, bool useDocuments,
            IReadOnlyList<SourceDocument> documents, Func<CancellationToken, Task> validateAccess, CancellationToken token) => new(await Run(token), false, 0, []);
    }
    internal sealed class AgentStore : IAgentMessageStore
    {
        internal AgentConversation Conversation { get; } = new(new() { AgentId = Guid.NewGuid(), AgentVersionId = Guid.NewGuid() }, new() { Model = "local" });
        internal List<ChatMessage> Messages { get; } = [];
        public Task<AgentConversation?> FindExecutableAsync(Guid userId, Guid chatId, CancellationToken token) => Task.FromResult<AgentConversation?>(Conversation);
        public Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid userId, Guid chatId, long excluded, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<ChatMessage>>([]);
        public void AddMessages(params ChatMessage[] messages) { foreach (var message in messages) { message.Id = Messages.Count + 1; Messages.Add(message); } }
        public Task SaveAsync(CancellationToken token) => Task.CompletedTask;
    }
    private sealed class Logs : ILoggerProvider, ILogger
    {
        internal List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        { lock (Messages) Messages.Add(formatter(state, exception) + exception); }
    }
}
