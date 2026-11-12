using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class RagRelevanceTests
{
    private const string NoEvidence = "В доступных документах не найдено подтверждающих источников.";
    private static BackendOptions Options(string? score = "0.75") => BackendOptions.Read(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["RAG_SEARCH_MIN_SCORE"] = score }).Build(), Path.GetTempPath())
        with
    { Vector = new("relevance-test", 4) };
    private static readonly SourceDocument[] Documents = [new("source.txt", "evidence")];

    [Fact]
    public async Task InventedCitationDoesNotEscapeThroughAnswerOrStream()
    {
        using var vectors = new Vectors();
        using var model = new ConversationContextTests.Model
        {
            ResponseOverride = JsonSerializer.Serialize(new
            {
                conflict = false,
                citations = new[] { new { chunkId = Guid.NewGuid(), quote = "evidence" } }
            })
        };
        var sent = new List<string>();
        var answer = await new RagPipeline(Options(null), model, new Scope(), vectors.Client)
            .AnswerInConversationAsync("question", [], true, Documents,
                onDelta: (delta, _) => { sent.Add(delta); return Task.CompletedTask; });
        Assert.Equal(ValidatedEvidenceAnswer.Unverified, answer.Answer);
        Assert.False(answer.UsedDocuments);
        Assert.Empty(answer.Sources);
        Assert.Empty(answer.Fragments);
        Assert.Equal(new[] { ValidatedEvidenceAnswer.Unverified }, sent);
    }

    [Theory]
    [InlineData("{\"supported\":false}")]
    [InlineData("invalid")]
    public async Task GroundedAgentRejectsUnconfirmedSemanticEvidenceEvenWhenOptionalVerificationIsOff(string verifierOutput)
    {
        using var vectors = new Vectors();
        using var model = new ConversationContextTests.Model { RelevanceOverride = verifierOutput };
        var pipeline = new RagPipeline(Options(null), model, new Scope(), vectors.Client);
        var result = await pipeline.AnswerForAgentAsync(new("local", "rules", "text", 4096, null, 512, RequireDomainEvidenceChecks: true),
            "What is the evidence?", [], true, Documents, _ => Task.CompletedTask, default);
        Assert.Equal(ValidatedEvidenceAnswer.Unverified, result.Answer);
        Assert.Empty(result.Sources);
        Assert.Equal(2, model.GenerationCalls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("1")]
    public void OptionalCosineThresholdHasNoInventedDefault(string? value)
    {
        var options = Options(value);
        Assert.Equal(string.IsNullOrEmpty(value) ? null : float.Parse(value, System.Globalization.CultureInfo.InvariantCulture), options.Rag.MinScore);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1.01")]
    [InlineData("-1.01")]
    [InlineData("0,5")]
    [InlineData("PRIVATE_VALUE")]
    public void InvalidThresholdHasSafeConfigurationError(string value)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => Options(value));
        Assert.Contains("RAG_SEARCH_MIN_SCORE", error.Message);
        Assert.DoesNotContain(value, error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptySearchWithCurrentIndexReturnsNoEvidenceWithoutModel(bool legacy)
    {
        using var vectors = new Vectors { Empty = true };
        using var model = new ConversationContextTests.Model();
        var pipeline = new RagPipeline(Options(), model, new Scope(), vectors.Client);
        if (legacy) Assert.Equal(NoEvidence, await pipeline.QueryDocumentsAsync("question", Documents));
        else
        {
            var deltas = new List<string>();
            var answer = await pipeline.AnswerInConversationAsync("question", [], true, Documents,
                onDelta: (delta, _) => { deltas.Add(delta); return Task.CompletedTask; });
            Assert.Equal(NoEvidence, answer.Answer);
            Assert.False(answer.UsedDocuments);
            Assert.Equal(1, answer.DocumentsSearched);
            Assert.Empty(answer.Sources);
            Assert.Equal(new[] { NoEvidence }, deltas);
        }
        Assert.Equal(0, model.GenerationCalls);
        Assert.Equal(0.75f, vectors.Threshold);
        Assert.Equal(pipeline.IndexKey(Documents[0]), Assert.Single(vectors.CountKeys));
        Assert.Equal(pipeline.IndexKey(Documents[0]), vectors.QueryKey);
        Assert.Equal(NoEvidence, (await pipeline.AnswerInConversationAsync("again", [], true, Documents)).Answer);
        Assert.Equal(1, vectors.Inner.IndexBuilds); // No reindex loop for a healthy but irrelevant corpus.
    }

    [Theory]
    [InlineData(0.74f, false)]
    [InlineData(0.75f, true)]
    [InlineData(0.76f, true)]
    public async Task ThresholdIsInclusiveAndDefensivelyCheckedOnReturnedScores(float score, bool relevant)
    {
        using var vectors = new Vectors { Score = score };
        using var model = new ConversationContextTests.Model();
        var answer = await new RagPipeline(Options(), model, new Scope(), vectors.Client)
            .AnswerInConversationAsync("question", [], true, Documents);
        Assert.Equal(relevant, answer.UsedDocuments);
        Assert.Equal(relevant ? 1 : 0, model.GenerationCalls);
        Assert.Equal(relevant ? new[] { "source.txt" } : [], answer.Sources);
    }

    [Fact]
    public async Task DisabledThresholdIsNotSentToQdrant()
    {
        using var vectors = new Vectors { Score = -0.5f };
        using var model = new ConversationContextTests.Model();
        var answer = await new RagPipeline(Options(null), model, new Scope(), vectors.Client)
            .AnswerInConversationAsync("question", [], true, Documents);
        Assert.Null(vectors.Threshold);
        Assert.True(answer.UsedDocuments);
    }

    [Fact]
    public async Task SearchLimitRemainsEnforcedWhenProviderReturnsTooManyPoints()
    {
        using var vectors = new Vectors(); using var model = new ConversationContextTests.Model();
        var options = Options(null) with { Rag = new(12, 0, 24, 2, 12) };
        var pipeline = new RagPipeline(options, model, new Scope(), vectors.Client);
        await pipeline.AnswerInConversationAsync("question", [], true,
            [new("source.txt", string.Concat(Enumerable.Repeat("порода ", 18)))]);
        using var body = JsonDocument.Parse(model.Generation!);
        var content = body.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!;
        using var message = JsonDocument.Parse(content);
        Assert.Equal(2, message.RootElement.GetProperty("retrievedDocuments").GetArrayLength());
    }

    [Fact]
    public async Task AgentNoEvidenceDoesNotInvokeGeneration()
    {
        using var vectors = new Vectors { Empty = true };
        using var model = new ConversationContextTests.Model();
        var answer = await new RagPipeline(Options(), model, new Scope(), vectors.Client).AnswerForAgentAsync(
            new("local", "instructions", "text", 4096, 0, 512), "question", [], true, Documents,
            _ => Task.CompletedTask, default);
        Assert.Equal(NoEvidence, answer.Answer);
        Assert.False(answer.UsedDocuments);
        Assert.Empty(answer.Sources);
        Assert.Equal(0, model.GenerationCalls);
    }

    [Fact]
    public async Task EachAuthorizedVersionMustExistBeforeReportingNoEvidence()
    {
        using var vectors = new Vectors { Empty = true };
        using var model = new ConversationContextTests.Model();
        var pipeline = new RagPipeline(Options(), model, new Scope(), vectors.Client);
        SourceDocument[] documents = [.. Documents, new("second.txt", "second evidence")];
        vectors.MissingKey = pipeline.IndexKey(documents[1]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.AnswerInConversationAsync("question", [], true, documents));
        Assert.Equal(2, vectors.CountKeys.Count);
        Assert.Equal(0, model.GenerationCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingCurrentVersionRemainsTechnicalFailureAndRetriesIndex(bool legacy)
    {
        using var vectors = new Vectors { Empty = true, Present = false };
        using var model = new ConversationContextTests.Model();
        var pipeline = new RagPipeline(Options(), model, new Scope(), vectors.Client);
        Task Run() => legacy ? pipeline.QueryDocumentsAsync("question", Documents)
            : pipeline.AnswerInConversationAsync("question", [], true, Documents);
        await Assert.ThrowsAsync<InvalidOperationException>(Run);
        await Assert.ThrowsAsync<InvalidOperationException>(Run);
        Assert.Equal(2, vectors.Inner.IndexBuilds);
        Assert.Equal(0, model.GenerationCalls);
    }

    [Fact]
    public async Task RevocationDuringEmptySearchIsNotConvertedIntoNoEvidenceSuccess()
    {
        using var vectors = new Vectors { Empty = true };
        using var model = new ConversationContextTests.Model();
        var pipeline = new RagPipeline(Options(), model, new Scope(), vectors.Client);
        Task Validate(CancellationToken _) => vectors.CountKeys.Count > 0
            ? Task.FromException(new ResourceAccessDeniedException()) : Task.CompletedTask;
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => pipeline.AnswerInConversationAsync(
            "question", [], true, Documents, validateAccess: Validate));
        Assert.Equal(0, model.GenerationCalls);
    }

    [Fact]
    public async Task QdrantFailureIsNotConvertedIntoNoEvidenceSuccess()
    {
        using var vectors = new Vectors { Fail = true };
        using var model = new ConversationContextTests.Model();
        await Assert.ThrowsAsync<RpcException>(() => new RagPipeline(Options(), model, new Scope(), vectors.Client)
            .AnswerInConversationAsync("question", [], true, Documents));
        Assert.Equal(0, model.GenerationCalls);
    }

    [Theory]
    [InlineData("query")]
    [InlineData("chat")]
    [InlineData("stream")]
    public async Task HttpNoEvidenceIsSuccessfulAndHasNoSources(string channel)
    {
        using var vectors = new Vectors { Empty = true };
        using var model = new ConversationContextTests.Model();
        var pipeline = new RagPipeline(Options(), model, new Scope(), vectors.Client);
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddSingleton<IAnswerGenerator>(pipeline);
            services.AddSingleton<IDocumentLibrary>(new ApplicationServicesTests.FakeDocuments { Documents = Documents });
        });
        await host.LoginAsync("user");
        var path = channel == "query" ? "/query" : $"/api/chats/{(await host.CreateChatAsync()).Id}/messages";
        if (channel == "stream") host.Client.DefaultRequestHeaders.Accept.ParseAdd("application/x-ndjson");
        using var response = await host.SendAsync(HttpMethod.Post, path, """{"prompt":"question","useDocuments":true}""");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(channel == "stream" ? text.Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1] : text);
        var payload = channel == "stream" ? body.RootElement.GetProperty("message") : body.RootElement;
        Assert.Equal(NoEvidence, payload.GetProperty(channel == "query" ? "answer" : "content").GetString());
        Assert.False(payload.GetProperty("usedDocuments").GetBoolean());
        Assert.Empty(payload.GetProperty("sources").EnumerateArray());
        Assert.Equal(1, payload.GetProperty("documentsSearched").GetInt32());
        Assert.Empty(payload.GetProperty("documentLinks").EnumerateArray());
        if (channel != "query") Assert.DoesNotContain(host.State.Messages, message => message.Status == doc_reader.Domain.Entities.ChatMessageStatus.Pending);
        if (channel == "stream") Assert.Equal("completed", body.RootElement.GetProperty("type").GetString());
        Assert.Equal(0, model.GenerationCalls);
    }

    private sealed class Scope : IDocumentScopeValidator
    {
        public Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask;
    }

    private sealed class Vectors : CallInvoker, IDisposable
    {
        internal ConcurrentGenerationTests.VectorInvoker Inner { get; } = new();
        internal QdrantClient Client { get; }
        internal bool Empty, Fail, Present = true;
        internal float Score = 1;
        internal float? Threshold;
        internal string? QueryKey;
        internal string? MissingKey;
        internal List<string> CountKeys { get; } = [];
        internal Vectors() => Client = new(new QdrantGrpcClient(this));
        public void Dispose() => Client.Dispose();
        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method,
            string? host, CallOptions options, TRequest request)
        {
            if (request is CountPoints count)
            {
                CountKeys.Add(count.Filter.Must[0].Field.Match.Keyword);
                object reply = new CountResponse { Result = new CountResult { Count = Present && CountKeys[^1] != MissingKey ? 1ul : 0ul } };
                return new(Task.FromResult((TResponse)reply), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
            }
            var call = Inner.AsyncUnaryCall(method, host, options, request);
            if (request is not QueryPoints query) return call;
            Threshold = query.HasScoreThreshold ? query.ScoreThreshold : null;
            QueryKey = query.Filter.Should[0].Field.Match.Keyword;
            async Task<TResponse> Reply()
            {
                if (Fail) throw new RpcException(new Status(StatusCode.Unavailable, "synthetic"));
                var result = await call.ResponseAsync;
                var points = (QueryResponse)(object)result!;
                if (Empty) points.Result.Clear();
                else foreach (var point in points.Result) point.Score = Score;
                return result;
            }
            return new(Reply(), call.ResponseHeadersAsync, call.GetStatus, call.GetTrailers, call.Dispose);
        }
        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> m, string? h, CallOptions o, TRequest r) => throw new NotSupportedException();
        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> m, string? h, CallOptions o, TRequest r) => throw new NotSupportedException();
        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> m, string? h, CallOptions o) => throw new NotSupportedException();
        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> m, string? h, CallOptions o) => throw new NotSupportedException();
    }
}
