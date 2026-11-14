using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;
using State = doc_reader.Tests.ApplicationServicesTests.State;

namespace doc_reader.Tests;

public sealed class MessageRequestHttpTests
{
    private const string Body = """{"prompt":"Привет","useDocuments":false}""";

    [Fact]
    public async Task LostLeaseDuringGenerationPreventsSuccessfulMessage()
    {
        var script = new Script { Block = true }; await using var host = await Start(script);
        await host.LoginAsync("user"); var chat = await host.CreateChatAsync(); Key(host, Guid.NewGuid());
        var store = (MemoryRequests)host.Services.GetRequiredService<IMessageRequestStore>();
        var send = host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", Body);
        await script.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try { store.FailLeaseValidation = true; }
        finally { script.Release.TrySetResult(); }
        using var response = await send;
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, script.Calls);
        Assert.DoesNotContain(host.State.Messages, message => message.Role == ChatMessageRole.Assistant && message.Status == ChatMessageStatus.Completed);
    }

    [Fact]
    public async Task OrphanedPendingRequestBecomesInterruptedWithoutRunningModel()
    {
        var script = new Script(); await using var host = await Start(script);
        await host.LoginAsync("user"); var chat = await host.CreateChatAsync(); var key = Guid.NewGuid();
        var store = (MemoryRequests)host.Services.GetRequiredService<IMessageRequestStore>();
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { prompt = "Привет", useDocuments = false, contextTokens = (int?)null, agent = false })));
        await store.BeginAsync(Guid.Empty, chat.Id, key, hash, false, default);
        Key(host, key);
        var path = $"/api/chats/{chat.Id}/messages";
        using var first = await host.SendAsync(HttpMethod.Post, path, Body);
        await Error(first, 409, "message_request_interrupted");
        using var retry = await host.SendAsync(HttpMethod.Post, path, Body);
        await Error(retry, 409, "message_request_interrupted");
        Assert.Equal(0, script.Calls);
    }

    [Fact]
    public async Task RetryRecoversSavedAssistantAfterBothFinalizationWritesFail()
    {
        var script = new Script(); await using var host = await Start(script);
        await host.LoginAsync("user"); var chat = await host.CreateChatAsync(); Key(host, Guid.NewGuid());
        var requests = (MemoryRequests)host.Services.GetRequiredService<IMessageRequestStore>();
        requests.CompletionFailuresRemaining = 2;
        var path = $"/api/chats/{chat.Id}/messages";
        using var first = await host.SendAsync(HttpMethod.Post, path, Body);
        Assert.NotEqual(HttpStatusCode.OK, first.StatusCode);
        using var retry = await host.SendAsync(HttpMethod.Post, path, Body);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(1, script.Calls);
        Assert.Equal(2, host.State.Messages.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransientReservationWriteFailureRecoversWithoutRunningGenerationAgain(bool afterCommit)
    {
        var script = new Script(); await using var host = await Start(script);
        await host.LoginAsync("user"); var chat = await host.CreateChatAsync(); Key(host, Guid.NewGuid());
        var requests = (MemoryRequests)host.Services.GetRequiredService<IMessageRequestStore>();
        requests.FailSuccessfulCompletionOnce = !afterCommit;
        requests.LoseSuccessfulCompletionAcknowledgementOnce = afterCommit;
        var path = $"/api/chats/{chat.Id}/messages";
        using var first = await host.SendAsync(HttpMethod.Post, path, Body);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var retry = await host.SendAsync(HttpMethod.Post, path, Body);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(1, script.Calls);
        Assert.Contains(host.State.Messages, message => message.Role == ChatMessageRole.Assistant && message.Status == ChatMessageStatus.Completed);
    }

    [Fact]
    public async Task MissingReservationAfterWriteFailureIsNotRecreated()
    {
        var script = new Script(); await using var host = await Start(script);
        await host.LoginAsync("user"); var chat = await host.CreateChatAsync(); var key = Guid.NewGuid(); Key(host, key);
        var requests = (MemoryRequests)host.Services.GetRequiredService<IMessageRequestStore>();
        requests.RemoveOnSuccessfulCompletion = true;
        using var first = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", Body);
        Assert.NotEqual(HttpStatusCode.OK, first.StatusCode);
        Assert.Null(await requests.FindAsync(Guid.Empty, chat.Id, key, default));
        Assert.Equal(1, script.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatReturnsSameMessageAndStreamingReplayHasOnlyCompleted(bool stream)
    {
        var script = new Script(); await using var host = await Start(script);
        await host.LoginAsync("user"); var chat = await host.CreateChatAsync(); Key(host, Guid.NewGuid());
        var path = $"/api/chats/{chat.Id}/messages";
        using var first = await host.SendAsync(HttpMethod.Post, path, Body);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var firstBody = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var id = firstBody.RootElement.GetProperty("id").GetString();
        if (stream) host.Client.DefaultRequestHeaders.Accept.ParseAdd("application/x-ndjson");
        using var repeat = await host.SendAsync(HttpMethod.Post, path, """{ "useDocuments":false, "prompt":"Привет" }""");
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        using var repeated = JsonDocument.Parse(await repeat.Content.ReadAsStringAsync());
        var message = stream ? repeated.RootElement.GetProperty("message") : repeated.RootElement;
        if (stream) Assert.Equal("completed", repeated.RootElement.GetProperty("type").GetString());
        Assert.Equal(id, message.GetProperty("id").GetString());
        Assert.Equal(1, script.Calls); Assert.Equal(2, host.State.Messages.Count);
    }

    [Fact]
    public async Task ConcurrentRetryIs409AndDoesNotQueueAnotherGeneration()
    {
        var script = new Script { Block = true }; await using var host = await Start(script);
        await host.LoginAsync("user"); var chat = await host.CreateChatAsync(); Key(host, Guid.NewGuid());
        var path = $"/api/chats/{chat.Id}/messages";
        var sending = host.SendAsync(HttpMethod.Post, path, Body);
        await script.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            using var retry = await host.SendAsync(HttpMethod.Post, path, Body);
            await Error(retry, 409, "message_request_in_progress");
            using var conflict = await host.SendAsync(HttpMethod.Post, path, """{"prompt":"other","useDocuments":false}""");
            await Error(conflict, 409, "idempotency_conflict");
            Assert.Equal(1, script.Calls); Assert.Equal(2, host.State.Messages.Count);
        }
        finally { script.Release.TrySetResult(); }
        using var first = await sending; Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var completed = await host.SendAsync(HttpMethod.Post, path, Body);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode); Assert.Equal(1, script.Calls);
    }

    [Theory]
    [InlineData("unknown", 503, "chat_generation_failed")]
    [InlineData("overload", 503, "inference_overloaded")]
    [InlineData("deadline", 503, "inference_deadline_exceeded")]
    [InlineData("context", 400, "context_limit_exceeded")]
    [InlineData("cancel", 503, "inference_timeout")]
    public async Task StoredFailureNeverRunsModelAgain(string kind, int status, string code)
    {
        var script = new Script { Failure = kind }; await using var host = await Start(script);
        await host.LoginAsync("user"); var chat = await host.CreateChatAsync(); Key(host, Guid.NewGuid());
        var path = $"/api/chats/{chat.Id}/messages";
        using var first = await host.SendAsync(HttpMethod.Post, path, Body);
        // Synthetic transport cancellation without HTTP abort is an inference runtime timeout on the first call.
        await Error(first, status, code);
        script.Failure = null; host.RequestId = "repeat-request";
        using var retry = await host.SendAsync(HttpMethod.Post, path, Body);
        await Error(retry, status, code);
        Assert.Equal(1, script.Calls); Assert.Equal(2, host.State.Messages.Count);
        Assert.DoesNotContain(host.State.Messages, message => message.Status == ChatMessageStatus.Pending);
    }

    [Theory]
    [InlineData("11111111111111111111111111111111")]
    [InlineData("bad")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("11111111-1111-1111-1111-111111111111,22222222-2222-2222-2222-222222222222")]
    public async Task InvalidHeaderIs400WithoutMessagesOrGeneration(string key)
    {
        var script = new Script(); await using var host = await Start(script);
        await host.LoginAsync("user"); var chat = await host.CreateChatAsync();
        host.Client.DefaultRequestHeaders.TryAddWithoutValidation("Idempotency-Key", key);
        using var response = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", Body);
        await Error(response, 400, "invalid_idempotency_key");
        Assert.Equal(0, script.Calls); Assert.Empty(host.State.Messages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DistinctOrMissingKeysPreserveIntentionalSameTextMessages(bool keys)
    {
        var script = new Script(); await using var host = await Start(script);
        await host.LoginAsync("user"); var chat = await host.CreateChatAsync();
        for (var i = 0; i < 2; i++)
        {
            if (keys) Key(host, Guid.NewGuid());
            using var response = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", Body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.Equal(2, script.Calls); Assert.Equal(4, host.State.Messages.Count);
    }

    [Fact]
    public async Task ClientAbortConsumesKeyAndReplayDoesNotRestartCanceledGeneration()
    {
        var script = new Script { Block = true }; await using var host = await Start(script);
        await host.LoginAsync("user"); var chat = await host.CreateChatAsync(); var key = Guid.NewGuid(); Key(host, key);
        using var csrf = await host.SendAsync(HttpMethod.Get, "/api/auth/csrf");
        using var csrfBody = JsonDocument.Parse(await csrf.Content.ReadAsStringAsync());
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/chats/{chat.Id}/messages")
        { Content = new StringContent(Body, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Add("Cookie", host.CookieHeader);
        request.Headers.Add("X-CSRF-TOKEN", csrfBody.RootElement.GetProperty("token").GetString());
        using var abort = new CancellationTokenSource();
        var sending = host.Client.SendAsync(request, abort.Token);
        await script.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); abort.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        var store = (MemoryRequests)host.Services.GetRequiredService<IMessageRequestStore>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!store.Interrupted(chat.Id, key)) await Task.Delay(10, deadline.Token);
        script.Block = false;
        using var retry = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", Body);
        await Error(retry, 409, "message_request_interrupted"); Assert.Equal(1, script.Calls);
        Assert.DoesNotContain(host.State.Messages, message => message.Status == ChatMessageStatus.Pending);
    }

    private static Task<Host> Start(Script script) => Host.StartAsync(configureServices: services =>
    {
        services.AddSingleton<IAnswerGenerator>(script);
        services.AddSingleton<IMessageRequestStore>(provider => new MemoryRequests((State)provider.GetRequiredService<IChatStore>()));
    });

    [Fact]
    public async Task SameKeyInDifferentOwnedChatsRepresentsIndependentRequests()
    {
        var script = new Script(); await using var host = await Start(script);
        await host.LoginAsync("user"); var first = await host.CreateChatAsync(); var second = await host.CreateChatAsync();
        Key(host, Guid.NewGuid());
        foreach (var id in new[] { first.Id, second.Id })
        {
            using var response = await host.SendAsync(HttpMethod.Post, $"/api/chats/{id}/messages", Body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.Equal(2, script.Calls); Assert.Equal(4, host.State.Messages.Count);
    }
    internal static void Key(Host host, Guid key)
    { host.Client.DefaultRequestHeaders.Remove("Idempotency-Key"); host.Client.DefaultRequestHeaders.Add("Idempotency-Key", key.ToString("D")); }
    internal static async Task Error(HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(); using var body = JsonDocument.Parse(text);
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), body.RootElement.GetProperty("requestId").GetString());
        Assert.DoesNotContain("PRIVATE_ERROR", text);
    }
    internal sealed class Script : IAnswerGenerator, IAgentAnswerGenerator
    {
        internal int Calls;
        internal bool Block;
        internal string? Failure;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private async Task<ChatAnswer> Run(bool use, IReadOnlyList<SourceDocument> docs, CancellationToken token)
        {
            Interlocked.Increment(ref Calls); Entered.TrySetResult();
            if (Block) await Release.Task.WaitAsync(token);
            if (Failure is not null) throw Failure switch
            {
                "overload" => new InferenceOverloadedException(),
                "deadline" => new InferenceTimeoutException(InferenceTimeoutStage.Request),
                "context" => new ContextLimitExceededException(),
                "cancel" => new OperationCanceledException(),
                _ => new InvalidOperationException("PRIVATE_ERROR")
            };
            return new("saved answer", use, docs.Count, use ? docs.Select(document => document.Source).ToArray() : []);
        }
        public async Task<string> QueryModelAsync(string prompt, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null) => (await Run(false, [], cancellationToken)).Answer;
        public async Task<string> QueryDocumentsAsync(string prompt, IReadOnlyList<SourceDocument> documents, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null) => (await Run(true, documents, cancellationToken)).Answer;
        public Task<ChatAnswer> AnswerInConversationAsync(string prompt, IReadOnlyList<ConversationTurn> history, bool useDocuments, IReadOnlyList<SourceDocument> documents, int? contextTokens = null,
            CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null, Func<string, CancellationToken, Task>? onDelta = null) => Run(useDocuments, documents, cancellationToken);
        public Task<ChatAnswer> AnswerForAgentAsync(AgentGenerationSettings settings, string prompt, IReadOnlyList<ConversationTurn> history, bool useDocuments, IReadOnlyList<SourceDocument> documents,
            Func<CancellationToken, Task> validateAccess, CancellationToken token) => Run(useDocuments, documents, token);
    }
    private sealed class MemoryRequests(State state) : IMessageRequestStore
    {
        private readonly ConcurrentDictionary<(Guid, Guid), SemaphoreSlim> locks = new();
        internal bool FailLeaseValidation;
        public Task ValidateLeaseAsync(Guid chat, Guid key, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (FailLeaseValidation || !locks.TryGetValue((chat, key), out var gate) || gate.CurrentCount != 0)
                throw new InvalidOperationException("Simulated lost request lease");
            return Task.CompletedTask;
        }
        public Task<IAsyncDisposable?> TryAcquireAsync(Guid chat, Guid key, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var gate = locks.GetOrAdd((chat, key), _ => new SemaphoreSlim(1, 1));
            return Task.FromResult<IAsyncDisposable?>(gate.Wait(0) ? new MemoryLease(gate) : null);
        }
        private sealed class MemoryLease(SemaphoreSlim gate) : IAsyncDisposable
        {
            public ValueTask DisposeAsync() { gate.Release(); return ValueTask.CompletedTask; }
        }
        internal bool FailSuccessfulCompletionOnce;
        internal int CompletionFailuresRemaining;
        internal bool LoseSuccessfulCompletionAcknowledgementOnce;
        internal bool RemoveOnSuccessfulCompletion;
        private readonly ConcurrentDictionary<(Guid, Guid), ChatMessageRequest> rows = new();
        internal bool Interrupted(Guid chat, Guid key)
        { if (!rows.TryGetValue((chat, key), out var row)) return false; lock (row) return row.Failure == MessageRequestFailure.Interrupted; }
        public Task<MessageRequestReservation?> BeginAsync(Guid owner, Guid chat, Guid key, string hash, bool agent, CancellationToken token)
        {
            var candidate = new ChatMessageRequest { ChatId = chat, Key = key, BodyHash = hash, CreatedAtUtc = DateTime.UtcNow };
            var row = rows.GetOrAdd((chat, key), candidate);
            return Task.FromResult<MessageRequestReservation?>(new(row, ReferenceEquals(row, candidate)));
        }
        public Task<ChatMessageRequest?> FindAsync(Guid owner, Guid chat, Guid key, CancellationToken token) =>
            Task.FromResult(rows.GetValueOrDefault((chat, key)));
        public Task SaveCompletedAsync(Guid owner, Guid chat, Guid key, long messageId,
            Func<CancellationToken, Task> saveChanges, CancellationToken token) => saveChanges(token);
        public async Task SaveInitialAsync(Guid owner, Guid chat, Guid key, ChatMessage assistant,
            Func<CancellationToken, Task> saveChanges, CancellationToken token)
        {
            await saveChanges(token);
            if (!await BindAsync(owner, chat, key, assistant.Id, token)) throw new InvalidOperationException("Unable to bind request.");
        }
        public Task<bool> InterruptAsync(Guid owner, Guid chat, Guid key, CancellationToken token)
        {
            var row = rows[(chat, key)];
            lock (row)
            {
                if (row.Status != MessageRequestStatus.Pending) return Task.FromResult(false);
                var message = state.Messages.SingleOrDefault(item => item.ChatId == chat && item.Id == row.AssistantMessageId);
                if (message?.Status == ChatMessageStatus.Completed) return Task.FromResult(false);
                if (message is { Role: ChatMessageRole.Assistant, Status: ChatMessageStatus.Pending })
                {
                    message.Status = ChatMessageStatus.Failed;
                    message.Content = "";
                    message.Sources = [];
                    message.SourceFragments = [];
                    message.DocumentsSearched = 0;
                    message.Error = "Запрос был прерван. Повторите запрос с новым ключом.";
                }
                row.Status = MessageRequestStatus.Failed;
                row.AssistantMessageId = null;
                row.Failure = MessageRequestFailure.Interrupted;
                return Task.FromResult(true);
            }
        }
        public Task<bool> BindAsync(Guid owner, Guid chat, Guid key, long messageId, CancellationToken token)
        {
            var row = rows[(chat, key)];
            lock (row)
            {
                if (row.Status != MessageRequestStatus.Pending || row.AssistantMessageId is not null) return Task.FromResult(false);
                row.AssistantMessageId = messageId;
                return Task.FromResult(true);
            }
        }
        public Task<bool> CompleteAsync(Guid owner, Guid chat, Guid key, long? message, MessageRequestFailure? failure, CancellationToken token)
        {
            if (message is not null && CompletionFailuresRemaining > 0)
            {
                CompletionFailuresRemaining--;
                throw new InvalidOperationException("Simulated unavailable reservation store");
            }
            if (message is not null && RemoveOnSuccessfulCompletion)
            {
                rows.TryRemove((chat, key), out _);
                throw new InvalidOperationException("Simulated removed reservation");
            }
            if (message is not null && FailSuccessfulCompletionOnce)
            {
                FailSuccessfulCompletionOnce = false;
                throw new InvalidOperationException("Simulated reservation write failure");
            }
            var row = rows[(chat, key)];
            lock (row)
            {
                if (row.Status != MessageRequestStatus.Pending) return Task.FromResult(false);
                if (failure is not null && row.AssistantMessageId is long pendingId)
                {
                    var pending = state.Messages.SingleOrDefault(item => item.ChatId == chat && item.Id == pendingId);
                    if (pending is { Role: ChatMessageRole.Assistant, Status: ChatMessageStatus.Pending })
                    {
                        pending.Status = ChatMessageStatus.Failed;
                        pending.Content = "";
                        pending.Sources = [];
                        pending.SourceFragments = [];
                        pending.DocumentsSearched = 0;
                        pending.Error = "Не удалось получить ответ. Повторите запрос с новым ключом.";
                    }
                }
                row.Status = failure == null ? MessageRequestStatus.Completed : MessageRequestStatus.Failed;
                row.AssistantMessageId = message; row.Failure = failure;
                if (message is not null && LoseSuccessfulCompletionAcknowledgementOnce)
                {
                    LoseSuccessfulCompletionAcknowledgementOnce = false;
                    throw new InvalidOperationException("Simulated lost commit acknowledgement");
                }
                return Task.FromResult(true);
            }
        }
        public Task<ChatMessage?> FindMessageAsync(Guid owner, Guid chat, long id, CancellationToken token) =>
            Task.FromResult(state.Messages.SingleOrDefault(message => message.Id == id && message.ChatId == chat));
    }
}
