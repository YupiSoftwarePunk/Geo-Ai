using System.Net;
using System.Text;
using System.Text.Json;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using Xunit;
using State = doc_reader.Tests.ApplicationServicesTests.State;
using FakeGenerator = doc_reader.Tests.ApplicationServicesTests.FakeGenerator;
using FakeDocuments = doc_reader.Tests.ApplicationServicesTests.FakeDocuments;

namespace doc_reader.Tests;

public sealed class ConcurrentGenerationTests
{
    [Fact]
    public async Task IndependentModelWorkersReceiveOverlappingGenerations()
    {
        var finish = Signal();
        var bothEntered = Signal();
        var ports = new List<int>();
        var handler = new ModelHandler(async (request, token) =>
        {
            lock (ports)
            {
                ports.Add(request.RequestUri!.Port);
                if (ports.Count == 2) bothEntered.TrySetResult();
            }
            await finish.Task.WaitAsync(token);
            return Json("{\"message\":{\"role\":\"assistant\",\"content\":\"answer\"},\"done\":true}\n");
        });
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["START_LOCAL_SERVICES"] = "true",
            ["INFERENCE_MAX_CONCURRENT_REQUESTS"] = "2"
        }).Build();
        var pipeline = new RagPipeline(BackendOptions.Read(configuration, Path.GetTempPath()), handler);
        var first = pipeline.AnswerInConversationAsync("first", [], false, []);
        var second = pipeline.AnswerInConversationAsync("second", [], false, []);
        try
        {
            await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new[] { 11434, 11435 }, ports.Order().ToArray());
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);
        }
        finally { finish.TrySetResult(); }
        Assert.All(await Task.WhenAll(first, second), answer => Assert.Equal("answer", answer.Answer));
    }

    [Fact]
    public async Task SeparateUsersGenerateBeforeEitherReplyCompletes()
    {
        var firstState = new State();
        var secondState = new State();
        var entered = new[] { Signal(), Signal() };
        var finish = Signal();
        var generators = entered.Select(signal => new FakeGenerator
        {
            OnStream = async (delta, token) =>
            {
                await delta("an", token);
                signal.TrySetResult();
                await finish.Task.WaitAsync(token);
                await delta("swer", token);
            }
        }).ToArray();
        var services = new[] { Service(firstState, generators[0]), Service(secondState, generators[1]) };
        var chats = await Task.WhenAll(services.Select(service => service.CreateAsync(null, default)));
        var replies = services.Select((service, index) => service.SendMessageAsync(
            chats[index].Id, "hello", false, null, default, (_, _) => Task.CompletedTask)).ToArray();
        try
        {
            await Task.WhenAll(entered.Select(signal => signal.Task)).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.All(replies, reply => Assert.False(reply.IsCompleted));
        }
        finally { finish.TrySetResult(); }
        var results = await Task.WhenAll(replies);
        Assert.All(results, reply => Assert.Equal("answer", reply!.Content));
        Assert.All(new[] { firstState, secondState }, state => Assert.Equal(2, state.Messages.Count));
    }

    [Fact]
    public async Task TwoRequestsInSameChatRemainOrderedAcrossServiceInstances()
    {
        var state = new State();
        var entered = Signal();
        var finish = Signal();
        var generator = new FakeGenerator
        {
            OnStream = async (delta, token) =>
            {
                entered.TrySetResult();
                await finish.Task.WaitAsync(token);
                await delta("answer", token);
            }
        };
        var firstService = Service(state, generator);
        var secondService = Service(state, generator);
        var chat = await firstService.CreateAsync(null, default);
        var first = firstService.SendMessageAsync(chat.Id, "first", false, null, default, (_, _) => Task.CompletedTask);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = secondService.SendMessageAsync(chat.Id, "second", false, null, default, (_, _) => Task.CompletedTask);
        try
        {
            Assert.Equal(1, generator.Calls);
            Assert.False(second.IsCompleted);
            Assert.Equal(2, state.Messages.Count);
        }
        finally { finish.TrySetResult(); }
        await Task.WhenAll(first, second);
        Assert.Equal(new[] { new ConversationTurn("user", "first"), new ConversationTurn("assistant", "answer") }, generator.History);
        Assert.Equal(4, state.Messages.Count);
    }

    [Fact]
    public async Task CancelingOneUserDoesNotStopAnotherUser()
    {
        var entered = Signal();
        using var cancellation = new CancellationTokenSource();
        var canceled = Service(new State(), new FakeGenerator
        {
            OnStream = async (_, token) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
        });
        var other = Service(new State(), new FakeGenerator());
        var firstChat = await canceled.CreateAsync(null, default);
        var otherChat = await other.CreateAsync(null, default);
        var first = canceled.SendMessageAsync(firstChat.Id, "hello", false, null, cancellation.Token, (_, _) => Task.CompletedTask);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var reply = await other.SendMessageAsync(otherChat.Id, "hello", false, null, default).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("answer", reply!.Content);
            Assert.False(first.IsCompleted);
        }
        finally { cancellation.Cancel(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DocumentGenerationOverlapsAndKeepsEachRetrievedSnapshot(bool conversation)
    {
        var finish = Signal();
        var bothGenerating = Signal();
        var prompts = new List<string>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var handler = new ModelHandler(async (request, token) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            if (request.RequestUri!.AbsolutePath == "/api/embed")
                return Json("{\"embeddings\":[[1.0,0.0]]}");
            var messages = body.RootElement.GetProperty("messages");
            prompts.Add(messages[messages.GetArrayLength() - 1].GetProperty("content").GetString()!);
            if (prompts.Count == 2) bothGenerating.TrySetResult();
            await finish.Task.WaitAsync(token);
            var content = EvidenceModelFixture.Respond(messages, "answer");
            return Json(JsonSerializer.Serialize(new { message = new { role = "assistant", content }, done = true }));
        });
        var vectors = new VectorInvoker();
        using var client = new QdrantClient(new QdrantGrpcClient(vectors));
        var pipeline = new RagPipeline(BackendOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["INFERENCE_MAX_CONCURRENT_REQUESTS"] = "2", ["EMBEDDING_DIMENSIONS"] = "2" }).Build(), Path.GetTempPath()), handler, new AllowedScope(), client);
        Task<string> Run(string name) => conversation
            ? Chat(name) : pipeline.QueryDocumentsAsync("question", [new(name + ".txt", name + " context")], timeout.Token);
        async Task<string> Chat(string name)
        {
            var reply = await pipeline.AnswerInConversationAsync("question", [], true,
                [new(name + ".txt", name + " context")], cancellationToken: timeout.Token);
            Assert.Equal(new[] { name + ".txt" }, reply.Sources);
            return reply.Answer;
        }
        var first = Run("first");
        var second = Run("second");
        try
        {
            await bothGenerating.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);
            Assert.Contains("first context", prompts[0]);
            Assert.DoesNotContain("second context", prompts[0]);
            Assert.Contains("second context", prompts[1]);
            Assert.Equal(2, vectors.IndexBuilds);
        }
        finally { finish.TrySetResult(); }
        var answers = await Task.WhenAll(first, second);
        Assert.Contains("first context", answers[0]);
        Assert.Contains("second context", answers[1]);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(value, Encoding.UTF8, "application/json")
    };
    private static ChatService Service(State state, FakeGenerator generator) => new(state, generator,
        new ChatHistoryOptions(12), PaginationOptions.Default, NullLogger<ChatService>.Instance, state, new FakeDocuments(), new AllowGenerationAccess(), new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);

    private sealed class AllowedScope : doc_reader.Application.Contracts.IDocumentScopeValidator
    {
        public Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask;
    }

    [Fact]
    public async Task RevocationDuringIndexVerificationStopsBeforeEmbeddingOrGeneration()
    {
        var allowed = true;
        var generationCalls = 0;
        var embeddingCalls = 0;
        var handler = new ModelHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/embed")
            {
                embeddingCalls++;
                return Task.FromResult(Json("{\"embeddings\":[[1.0,0.0]]}"));
            }
            generationCalls++;
            return Task.FromResult(Json("{\"message\":{\"role\":\"assistant\",\"content\":\"unexpected\"},\"done\":true}\n"));
        });
        var vectors = new VectorInvoker();
        using var client = new QdrantClient(new QdrantGrpcClient(vectors));
        var options = BackendOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["EMBEDDING_DIMENSIONS"] = "2" }).Build(), Path.GetTempPath());
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(options), handler, new AllowedScope(), client);
        var source = new SourceDocument("test.txt", "CONFIDENTIAL", Guid.NewGuid(), new string('a', 64),
            Fragments: [new SourceFragment("CONFIDENTIAL", 0)]);
        await pipeline.IndexAsync(source, _ => Task.CompletedTask, default);
        var embeddingsBeforeQuery = embeddingCalls;
        vectors.OnCount = () => allowed = false;
        Task Validate(CancellationToken _) => allowed ? Task.CompletedTask : Task.FromException(new doc_reader.Application.Exceptions.ResourceAccessDeniedException());
        await Assert.ThrowsAsync<doc_reader.Application.Exceptions.ResourceAccessDeniedException>(() =>
            pipeline.AnswerInConversationAsync("question", [], true, [source], validateAccess: Validate));
        Assert.Equal(0, generationCalls);
        Assert.Equal(embeddingsBeforeQuery, embeddingCalls);
    }

    private sealed class ModelHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    internal sealed class VectorInvoker : CallInvoker
    {
        private bool _exists;
        private VectorParams? _vectorParameters;
        private PointStruct[] _points = [];
        internal Action? OnCount { get; set; }
        public int IndexBuilds { get; private set; }
        internal VectorInvoker(VectorParams? existing = null) { _exists = existing is not null; _vectorParameters = existing; }
        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method,
            string? host, CallOptions options, TRequest request)
        {
            object response = request switch
            {
                CollectionExistsRequest => new CollectionExistsResponse { Result = new CollectionExists { Exists = _exists } },
                CreateCollection create => Create(create),
                GetCollectionInfoRequest => new GetCollectionInfoResponse
                {
                    Result = new CollectionInfo
                    {
                        Config = new CollectionConfig
                        {
                            Params = new CollectionParams
                            { VectorsConfig = new VectorsConfig { Params = _vectorParameters } }
                        }
                    }
                },
                DeleteCollection => new CollectionOperationResponse { Result = true },
                UpsertPoints points => Upsert(points),
                DeletePoints => new PointsOperationResponse { Result = new UpdateResult { Status = UpdateStatus.Completed } },
                CountPoints count => Count(count),
                QueryPoints => Query(),
                _ => throw new InvalidOperationException("Unexpected vector operation: " + method.Name)
            };
            return new(Task.FromResult((TResponse)response), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
        }
        private CollectionOperationResponse Create(CreateCollection request) { _exists = true; _points = []; _vectorParameters = request.VectorsConfig.Params; return new() { Result = true }; }
        private PointsOperationResponse Upsert(UpsertPoints points) { _points = points.Points.ToArray(); IndexBuilds++; return new() { Result = new UpdateResult { Status = UpdateStatus.Completed } }; }
        private CountResponse Count(CountPoints count)
        {
            OnCount?.Invoke();
            return new CountResponse
            {
                Result = new CountResult
                {
                    Count = (ulong)_points.Count(point =>
                point.Payload.TryGetValue("document_key", out var key) && key.StringValue == count.Filter.Must[0].Field.Match.Keyword)
                }
            };
        }
        private QueryResponse Query()
        {
            var result = new QueryResponse();
            foreach (var point in _points)
            {
                var scored = new ScoredPoint { Id = point.Id, Score = 1 };
                scored.Payload.Add(point.Payload);
                result.Result.Add(scored);
            }
            return result;
        }
        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) => throw new NotSupportedException();
        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) => throw new NotSupportedException();
        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options) => throw new NotSupportedException();
        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options) => throw new NotSupportedException();
    }
}
