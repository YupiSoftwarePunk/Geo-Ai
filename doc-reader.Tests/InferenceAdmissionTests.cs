using System.Net;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using State = doc_reader.Tests.ApplicationServicesTests.State;
using Documents = doc_reader.Tests.ApplicationServicesTests.FakeDocuments;
using Generator = doc_reader.Tests.ApplicationServicesTests.FakeGenerator;

namespace doc_reader.Tests;

public sealed class InferenceAdmissionTests
{
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static BackendOptions Options(string provider = "ollama") => BackendOptions.Read(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["INFERENCE_PROVIDER"] = provider,
            ["INFERENCE_BASE_URL"] = "http://127.0.0.1:8000/v1/",
            ["INFERENCE_MODEL"] = "local",
            ["INFERENCE_CONTEXT_LENGTH"] = "4096",
            ["INFERENCE_REQUEST_TIMEOUT_SECONDS"] = "10"
        }).Build(), Path.GetTempPath());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitingForSameChatDoesNotOccupyInferenceQueue(bool agentChat)
    {
        using var executor = new InferenceExecutor(InferenceRequestLimits.Default with { QueueCapacity = 1 });
        var entered = Signal();
        var release = Signal();
        using var model = new Model(async (request, token) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return Answer(request);
        });
        var pipeline = new RagPipeline(Options(), model, executor: executor);
        var state = new State();
        var store = new AgentStore();
        var agent = AgentService(store, pipeline, state, executor);
        var chat = new ChatService(state, pipeline, new(12), PaginationOptions.Default,
            NullLogger<ChatService>.Instance, state, new Documents(), new AllowGenerationAccess(), executor, inputLimits: TestPromptLimits.Default);
        var id = agentChat ? store.Conversation.Chat.Id : (await chat.CreateAsync("chat", default)).Id;
        Task Send(CancellationToken token) => agentChat
            ? agent.SendAsync(id, "question", false, token)
            : chat.SendMessageAsync(id, "question", false, null, token);
        var first = Send(default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        var sameChat = Send(cancellation.Token);
        Assert.Equal(0, executor.QueuedRequests);
        var other = pipeline.QueryModelAsync("another user");
        Assert.Equal(1, executor.QueuedRequests);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sameChat);
        Assert.Equal(1, executor.QueuedRequests);
        release.TrySetResult();
        await first;
        Assert.Equal("answer", await other);
    }

    [Fact]
    public async Task WaitingForChatLockRespectsInferenceQueueTimeout()
    {
        var clock = new ManualInferenceClock();
        using var executor = new InferenceExecutor(new(1, 1, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)), clock);
        var entered = Signal(); var release = Signal();
        using var model = new Model(async (request, token) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return Answer(request);
        });
        var pipeline = new RagPipeline(Options(), model, executor: executor);
        var state = new State();
        var chat = new ChatService(state, pipeline, new(12), PaginationOptions.Default,
            NullLogger<ChatService>.Instance, state, new Documents(), new AllowGenerationAccess(), executor, inputLimits: TestPromptLimits.Default);
        var id = (await chat.CreateAsync("chat", default)).Id;
        var first = chat.SendMessageAsync(id, "first", false, null, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var waiting = chat.SendMessageAsync(id, "second", false, null, default);
        clock.Advance(TimeSpan.FromSeconds(3));
        var error = await Assert.ThrowsAsync<InferenceTimeoutException>(() => waiting);
        Assert.Equal(InferenceTimeoutStage.Queue, error.Stage);
        release.TrySetResult();
        await first;
    }

    [Theory]
    [InlineData("ollama", 0)]
    [InlineData("ollama", 1)]
    [InlineData("ollama", 2)]
    [InlineData("ollama", 3)]
    [InlineData("ollama", 4)]
    [InlineData("ollama", 5)]
    [InlineData("openai", 0)]
    [InlineData("openai", 1)]
    [InlineData("openai", 2)]
    [InlineData("openai", 3)]
    [InlineData("openai", 4)]
    public async Task RevokedQueuedRequestCannotStartModelSearchOrEmbeddings(string provider, int operation)
    {
        using var executor = new InferenceExecutor(InferenceRequestLimits.Default);
        var release = Signal();
        var entered = Signal();
        var calls = 0;
        using var model = new Model(async (request, token) =>
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return Answer(request);
        });
        var pipeline = new RagPipeline(Options(provider), model, executor: executor);
        var first = pipeline.QueryModelAsync("first");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var allowed = true;
        var checks = 0;
        Task Validate(CancellationToken token)
        {
            checks++;
            return allowed ? Task.CompletedTask : throw new ResourceAccessDeniedException();
        }
        SourceDocument[] documents = [new("private.txt", "private document", Guid.NewGuid())];
        Task waiting = operation switch
        {
            0 => pipeline.QueryModelAsync("queued", validateAccess: Validate),
            1 => pipeline.AnswerInConversationAsync("queued", [], false, [], validateAccess: Validate),
            2 => pipeline.AnswerForAgentAsync(new("local", "", "text", 4096, null, null), "queued", [], false, [], Validate, default),
            3 => pipeline.QueryDocumentsAsync("queued", documents, validateAccess: Validate),
            4 => pipeline.AnswerInConversationAsync("queued", [], true, documents, validateAccess: Validate),
            _ => pipeline.IngestDocumentsAsync(documents, validateAccess: Validate)
        };
        Assert.Equal(1, executor.QueuedRequests);
        Assert.Equal(0, checks);
        allowed = false;
        release.TrySetResult();
        await first;
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => waiting);
        Assert.Equal(1, checks);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task QueryChatAndAgentShareAdmissionAndNestedRagDoesNotConsumeAnotherSlot()
    {
        using var executor = new InferenceExecutor(InferenceRequestLimits.Default with { QueueCapacity = 1 });
        var entered = Signal();
        var release = Signal();
        var calls = 0;
        using var model = new Model(async (request, token) =>
        {
            calls++;
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return Answer(request);
        });
        var pipeline = new RagPipeline(Options(), model, executor: executor);
        var state = new State();
        var query = new QueryService(pipeline, new Documents(), state, new AllowGenerationAccess(), executor, inputLimits: TestPromptLimits.Default);
        var first = query.QueryAsync("first", false, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var chat = new ChatService(state, new Generator(), new(12), PaginationOptions.Default,
            NullLogger<ChatService>.Instance, state, new Documents(), new AllowGenerationAccess(), executor, inputLimits: TestPromptLimits.Default);
        var id = (await chat.CreateAsync("own chat", default)).Id;
        var second = chat.SendMessageAsync(id, "queued", false, null, default);
        Assert.Empty(state.Messages);
        var store = new AgentStore();
        var agent = AgentService(store, pipeline, state, executor);
        await Assert.ThrowsAsync<InferenceOverloadedException>(() => agent.SendAsync(store.Conversation.Chat.Id, "full", false, default));
        Assert.Empty(store.Messages);
        release.TrySetResult();
        await first;
        Assert.Equal("answer", (await second)!.Content);
        Assert.Equal("answer", (await agent.SendAsync(store.Conversation.Chat.Id, "now free", false, default))!.Content);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("chat")]
    [InlineData("stream")]
    [InlineData("agent")]
    public async Task DeadlineCancelsRuntimeAndPersistsFailedMessage(string channel)
    {
        var clock = new ManualInferenceClock();
        using var executor = new InferenceExecutor(new(1, 1, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)), clock);
        var entered = Signal();
        using var model = new Model(async (request, token) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return Answer(request);
        });
        var pipeline = new RagPipeline(Options(), model, executor: executor);
        var state = new State();
        var store = new AgentStore();
        Task pending;
        if (channel == "agent") pending = AgentService(store, pipeline, state, executor).SendAsync(store.Conversation.Chat.Id, "hello", false, default);
        else
        {
            var service = new ChatService(state, pipeline, new(12), PaginationOptions.Default,
                NullLogger<ChatService>.Instance, state, new Documents(), new AllowGenerationAccess(), executor, inputLimits: TestPromptLimits.Default);
            var id = (await service.CreateAsync("safe", default)).Id;
            pending = service.SendMessageAsync(id, "hello", false, null, default,
                channel == "stream" ? (_, _) => Task.CompletedTask : null);
        }
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(11));
        var error = await Assert.ThrowsAsync<InferenceTimeoutException>(() => pending);
        Assert.Equal(InferenceTimeoutStage.Request, error.Stage);
        var assistant = Assert.Single(channel == "agent" ? store.Messages : state.Messages, message => message.Role == ChatMessageRole.Assistant);
        Assert.Equal(ChatMessageStatus.Failed, assistant.Status);
        Assert.Empty(assistant.Content);
        Assert.Equal(CancellationToken.None, channel == "agent" ? store.LastSaveToken : state.LastSaveToken);
        Assert.Equal(1, await executor.ExecuteAsync(_ => Task.FromResult(1), default));
    }

    private static AgentMessageService AgentService(AgentStore store, RagPipeline pipeline, State state, IInferenceExecutor executor) =>
        new(store, pipeline, new EmptyAgentDocuments(), new Documents(), new AllowGenerationAccess(), state, new(12), NullLogger<AgentMessageService>.Instance, executor, inputLimits: TestPromptLimits.Default);

    [Fact]
    public async Task EmbeddingsHoldTheSameCapacityAsGenerationAndReleaseItOnCancellation()
    {
        using var executor = new InferenceExecutor(InferenceRequestLimits.Default with { QueueCapacity = 1 });
        using var cancellation = new CancellationTokenSource();
        var embeddingEntered = Signal();
        var active = 0;
        var peak = 0;
        using var model = new Model(async (request, token) =>
        {
            var concurrent = Interlocked.Increment(ref active);
            peak = Math.Max(peak, concurrent);
            try
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/embed", StringComparison.Ordinal))
                {
                    embeddingEntered.TrySetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }
                return Answer(request);
            }
            finally { Interlocked.Decrement(ref active); }
        });
        var pipeline = new RagPipeline(Options(), model, new AllowedScope(), executor: executor);
        var embedding = pipeline.IngestDocumentsAsync([new("file.txt", "private document", Guid.NewGuid())], cancellation.Token);
        await embeddingEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var generation = pipeline.QueryModelAsync("queued generation");
        Assert.Equal(1, executor.QueuedRequests);
        await Assert.ThrowsAsync<InferenceOverloadedException>(() => pipeline.QueryModelAsync("full"));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => embedding);
        Assert.Equal("answer", await generation);
        Assert.Equal(1, peak);
        Assert.Equal(0, active);
    }

    [Fact]
    public async Task SameChatLockWaitersAreBoundedAndTheirDeadlineStillExpires()
    {
        var clock = new ManualInferenceClock();
        using var executor = new InferenceExecutor(new(2, 1, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)), clock);
        var entered = Signal();
        var release = Signal();
        var state = new State();
        var generator = new Generator
        {
            OnStream = async (_, token) =>
            {
                entered.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { await release.Task; }
            }
        };
        var service = new ChatService(state, generator, new(12), PaginationOptions.Default,
            NullLogger<ChatService>.Instance, state, new Documents(), new AllowGenerationAccess(), executor, inputLimits: TestPromptLimits.Default);
        var chatId = (await service.CreateAsync("safe", default)).Id;
        Task Send() => service.SendMessageAsync(chatId, "hello", false, null, default, (_, _) => Task.CompletedTask);
        var first = Send();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = Send(); // Waits for the chat without occupying a model slot.
        await Assert.ThrowsAsync<InferenceOverloadedException>(Send);
        Assert.Equal(0, executor.QueuedRequests);
        try
        {
            // Keep the lock until all manual timer callbacks have canceled its waiters.
            // Releasing it between callbacks makes the assertion depend on thread scheduling.
            clock.Advance(TimeSpan.FromSeconds(11));
            await Assert.ThrowsAsync<InferenceTimeoutException>(() => second);
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAsync<InferenceTimeoutException>(() => first);
        Assert.Equal(1, generator.Calls);
        Assert.DoesNotContain(state.Messages, message => message.Status == ChatMessageStatus.Pending);
        Assert.Equal(1, await executor.ExecuteAsync(_ => Task.FromResult(1), default));
    }

    private sealed class AllowedScope : IDocumentScopeValidator
    {
        public Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask;
    }

    private static HttpResponseMessage Answer(HttpRequestMessage request) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(request.RequestUri!.AbsolutePath.Contains("chat/completions", StringComparison.Ordinal)
            ? """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"answer"}}]}"""
            : request.RequestUri.AbsolutePath.EndsWith("/chat", StringComparison.Ordinal)
                ? """{"message":{"role":"assistant","content":"answer"},"done":true}""" + "\n"
                : """{"response":"answer","done":true}""")
    };

    private sealed class Model(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class AgentStore : IAgentMessageStore
    {
        internal AgentConversation Conversation { get; } = new(new() { AgentId = Guid.NewGuid(), AgentVersionId = Guid.NewGuid() }, new() { Model = "local", ContextTokens = 4096 });
        internal List<ChatMessage> Messages { get; } = [];
        internal CancellationToken LastSaveToken;
        public Task<AgentConversation?> FindExecutableAsync(Guid userId, Guid chatId, CancellationToken token) => Task.FromResult<AgentConversation?>(Conversation);
        public Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid userId, Guid chatId, long excluded, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<ChatMessage>>([]);
        public void AddMessages(params ChatMessage[] messages) { foreach (var message in messages) { message.Id = Messages.Count + 1; Messages.Add(message); } }
        public Task SaveAsync(CancellationToken token) { LastSaveToken = token; return Task.CompletedTask; }
    }
}
