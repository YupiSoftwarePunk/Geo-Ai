using System.Net;
using System.Text;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using Xunit;

namespace doc_reader.Tests;

public sealed class ConversationContextTests
{
    [Fact]
    public void KeepsCurrentQuestionAndInstructionsAndNewestCompleteExchanges()
    {
        ConversationTurn[] history = [new("assistant", "orphan"), new("user", new string('x', 4000)), new("assistant", "old"),
            new("user", "последний вопрос"), new("assistant", "последний ответ"), new("user", "unfinished")];
        var result = ConversationContextBuilder.Build("инструкции", "текущий вопрос", history, [], 512, 64, 32);
        Assert.Equal(new[] { "инструкции", "последний вопрос", "последний ответ", "текущий вопрос" }, result.Messages.Select(turn => turn.Content));
        Assert.True(ConversationContextBuilder.Estimate(result.Messages) + 64 + 32 <= 512);
        Assert.Empty(result.Sources);
    }

    [Fact]
    public void DoesNotSkipAnOversizedRecentExchangeToResurrectOlderContext()
    {
        var result = ConversationContextBuilder.Build("rules", "current", [new("user", "old"), new("assistant", "old answer"),
            new("user", new string('x', 1000)), new("assistant", "new answer")], [], 512, 64, 32);
        Assert.Equal(2, result.Messages.Count);
    }

    [Fact]
    public async Task OpenAiGenerationUsesSeparateOllamaEmbeddingTransport()
    {
        var options = Options(true) with { Vector = new("mixed-provider-test", 4) };
        using var generation = new Model(); using var embeddings = new Model();
        using var vectors = new QdrantClient(new QdrantGrpcClient(new ConcurrentGenerationTests.VectorInvoker()));
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(options), generation, new Scope(), vectors, embeddingHandler: embeddings);

        await pipeline.IndexAsync(new("source.txt", "Русский документ"), _ => Task.CompletedTask, default);
        await pipeline.AnswerInConversationAsync("Вопрос", [], false, []);

        Assert.Equal(1, embeddings.EmbedCalls);
        Assert.Equal(0, embeddings.GenerationCalls);
        Assert.Equal(0, generation.EmbedCalls);
        Assert.Equal(1, generation.GenerationCalls);
    }

    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(512, 512, 256)]
    [InlineData(512, 64, 32)]
    public void RejectsOversizedFixedInputInsteadOfTruncatingIt(int window, int output, int overhead)
    {
        var error = Assert.Throws<ContextLimitExceededException>(() => ConversationContextBuilder.Build("PRIVATE_INSTRUCTIONS",
            new string('я', 1000), [], [], window, output, overhead));
        Assert.DoesNotContain("PRIVATE_INSTRUCTIONS", error.ToString());
    }

    [Fact]
    public void TrimsDocumentTextAtUnicodeBoundariesAndReportsOnlyIncludedSources()
    {
        var result = ConversationContextBuilder.Build("rules", "вопрос", [],
            [new("folder/первый.txt", string.Concat(Enumerable.Repeat("😀текст", 1000))), new("second.txt", "not included")], 512, 64, 32);
        Assert.Equal(new[] { "folder/первый.txt" }, result.Sources);
        using var payload = JsonDocument.Parse(result.Messages[^1].Content);
        Assert.Equal("первый.txt", payload.RootElement.GetProperty("retrievedDocuments")[0].GetProperty("source").GetString());
        Assert.DoesNotContain("folder/", result.Messages[^1].Content);
        Assert.DoesNotContain("not included", result.Messages[^1].Content);
        Assert.Equal(result.Messages[^1].Content, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(result.Messages[^1].Content)));
        Assert.True(ConversationContextBuilder.Estimate(result.Messages) + 64 + 32 <= 512);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PipelineSendsBoundedContextAndExplicitOutputLimitThroughBothTransports(bool openAi)
    {
        var options = Options(openAi); using var model = new Model();
        var pipeline = new RagPipeline(options, model);
        ConversationTurn[] history = [new("user", new string('x', 6000)), new("assistant", "old answer"), new("user", "Привет"), new("assistant", "Здравствуйте")];
        var result = await pipeline.AnswerInConversationAsync("Продолжим", history, false, [], contextTokens: 2048);
        Assert.Equal("ответ", result.Answer);
        using var body = JsonDocument.Parse(model.Generation!);
        var messages = body.RootElement.GetProperty("messages").Deserialize<ConversationTurn[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(new[] { "Привет", "Здравствуйте", "Продолжим" }, messages.Skip(1).Select(turn => turn.Content));
        Assert.True(ConversationContextBuilder.Estimate(messages) + 512 + 256 <= 2048);
        Assert.Equal(512, openAi ? body.RootElement.GetProperty("max_tokens").GetInt32() : body.RootElement.GetProperty("options").GetProperty("num_predict").GetInt32());
        Assert.Equal(1, model.GenerationCalls);
    }

    [Fact]
    public async Task ConfirmedSamplingResultBypassesRetrievalAndRejectsAlteredModelNumbers()
    {
        var analysis = new doc_reader.Application.Services.SamplingTableAnalyzer().Analyze(
            SamplingTableAnalyzerTests.Snapshot(), SamplingTableAnalyzerTests.Request());
        var data = JsonSerializer.SerializeToElement(analysis, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var model = new Model { ResponseOverride = "{\"difference\":999}" };
        var pipeline = new RagPipeline(Options(false), model, new Scope());
        var source = new SourceDocument("samples.xlsx", "", analysis.Criteria.DocumentId, analysis.Criteria.ContentHash);
        var answer = await pipeline.AnswerForAgentAsync(new("local", "rules", "text", 16000, 0, 512, SamplingResult: data),
            "Покажи расчёт", [], true, [source], _ => Task.CompletedTask, default);
        Assert.True(answer.UsedDocuments);
        Assert.Contains("\"difference\": 7", answer.Answer);
        Assert.DoesNotContain("999", answer.Answer);
        Assert.Equal(0, model.EmbedCalls);
        using var request = JsonDocument.Parse(model.Generation!);
        var prompt = request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        using var user = JsonDocument.Parse(prompt);
        Assert.Equal(7m, user.RootElement.GetProperty("confirmedSamplingAnalysis").GetProperty("comparison").GetProperty("difference").GetDecimal());
    }

    [Fact]
    public void LongDocumentsDoNotStarveTheLatestFollowUpExchange()
    {
        var result = ConversationContextBuilder.Build("rules", "поясни это", [new("user", "что за порода?"), new("assistant", "гранит")],
            [new("source.txt", new string('я', 4000))], 512, 64, 32);
        Assert.Equal(new[] { "что за порода?", "гранит" }, result.Messages.Skip(1).SkipLast(1).Select(turn => turn.Content));
        using var payload = JsonDocument.Parse(result.Messages[^1].Content);
        Assert.Equal("поясни это", payload.RootElement.GetProperty("question").GetString());
        Assert.Equal(new[] { "source.txt" }, result.Sources);
        Assert.True(ConversationContextBuilder.Estimate(result.Messages) + 64 + 32 <= 512);
    }

    [Fact]
    public async Task AgentInstructionsFormatAndExplicitOutputLimitAreIncludedInBudget()
    {
        using var model = new Model(); var pipeline = new RagPipeline(Options(false), model);
        await pipeline.AnswerForAgentAsync(new("pinned-model", "Правила агента", "Краткий текст", 2048, 0.1, 64), "Вопрос", [], false, [], _ => Task.CompletedTask, default);
        using var body = JsonDocument.Parse(model.Generation!);
        var system = body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.Contains("Правила агента", system); Assert.Contains("Краткий текст", system);
        Assert.Equal(64, body.RootElement.GetProperty("options").GetProperty("num_predict").GetInt32());
        Assert.Equal("pinned-model", body.RootElement.GetProperty("model").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OversizedQuestionIsRejectedBeforeEmbeddingOrGeneration(bool useDocuments)
    {
        using var model = new Model(); var pipeline = new RagPipeline(Options(false), model, new Scope());
        await Assert.ThrowsAsync<ContextLimitExceededException>(() => pipeline.AnswerInConversationAsync(new string('я', 3000), [], useDocuments,
            useDocuments ? [new("source.txt", "text")] : []));
        Assert.Equal(0, model.GenerationCalls); Assert.Equal(0, model.EmbedCalls);
    }

    [Fact]
    public async Task RagBoundsActualRetrievedTextAndEmbeddingHistory()
    {
        var options = Options(false) with { Vector = new("context-test", 4), Rag = new(10000, 0, 24, 5, 12) };
        using var model = new Model(); using var vectors = new QdrantClient(new QdrantGrpcClient(new ConcurrentGenerationTests.VectorInvoker()));
        var pipeline = new RagPipeline(options, model, new Scope(), vectors);
        var answer = await pipeline.AnswerInConversationAsync("Вопрос", [new("user", new string('x', 10000)), new("assistant", "old")], true,
            [new("source.txt", string.Concat(Enumerable.Repeat("Данные😀", 500)))]);
        Assert.Equal(new[] { "source.txt" }, answer.Sources);
        Assert.Empty(answer.Fragments); // Temporary evidence must not become a catalog document link.
        using var body = JsonDocument.Parse(model.Generation!);
        var messages = body.RootElement.GetProperty("messages").Deserialize<ConversationTurn[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.True(ConversationContextBuilder.Estimate(messages) + 512 + 256 <= 4096);
        Assert.DoesNotContain("Данные", messages[0].Content);
        using var payload = JsonDocument.Parse(messages[^1].Content);
        Assert.Contains("Данные😀", payload.RootElement.GetProperty("retrievedDocuments")[0].GetProperty("text").GetString());
        Assert.Equal("Вопрос", payload.RootElement.GetProperty("question").GetString());
        Assert.DoesNotContain(new string('x', 1000), model.LastEmbedding!);
    }

    [Theory]
    [InlineData("INFERENCE_MAX_OUTPUT_TOKENS", "0")]
    [InlineData("INFERENCE_MAX_OUTPUT_TOKENS", "SECRET")]
    [InlineData("INFERENCE_CONTEXT_OVERHEAD_TOKENS", "-1")]
    public void InvalidBudgetConfigurationIsRejectedSafely(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        var error = Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(configuration, Path.GetTempPath()));
        Assert.Contains(key, error.Message); Assert.DoesNotContain("SECRET", error.Message);
    }

    private static BackendOptions Options(bool openAi) => BackendOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(openAi
        ? new Dictionary<string, string?>
        {
            ["INFERENCE_PROVIDER"] = "openai",
            ["INFERENCE_BASE_URL"] = "http://127.0.0.1:8000/v1/",
            ["INFERENCE_MODEL"] = "local",
            ["INFERENCE_CONTEXT_LENGTH"] = "4096",
            ["INFERENCE_REQUEST_TIMEOUT_SECONDS"] = "30"
        }
        : []).Build(), Path.GetTempPath());

    private sealed class Scope : IDocumentScopeValidator
    { public Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask; }

    internal sealed class Model : HttpMessageHandler
    {
        internal string? Generation, LastEmbedding, ResponseOverride, RelevanceOverride;
        internal int GenerationCalls, EmbedCalls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var text = await request.Content!.ReadAsStringAsync(token);
            if (request.RequestUri!.AbsolutePath == "/api/embed")
            {
                LastEmbedding = text; EmbedCalls++;
                using var input = JsonDocument.Parse(text);
                var vectors = Enumerable.Range(0, input.RootElement.GetProperty("input").GetArrayLength()).Select(_ => new[] { 1f, 0, 0, 0 });
                return Json(JsonSerializer.Serialize(new { embeddings = vectors }));
            }
            Generation = text; GenerationCalls++;
            if (request.RequestUri.AbsolutePath == "/api/generate") return Json("""{"response":"ответ","done":true}""");
            using var generation = JsonDocument.Parse(text);
            var messages = generation.RootElement.GetProperty("messages");
            var system = messages[0].GetProperty("content").GetString();
            var answer = RelevanceOverride is not null && system?.Contains("Assess whether the selected verbatim quotes", StringComparison.Ordinal) == true
                ? RelevanceOverride : ResponseOverride ?? EvidenceModelFixture.Respond(messages, "ответ");
            return Json(request.RequestUri.AbsolutePath.StartsWith("/v1/")
                ? JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = answer } } } })
                : JsonSerializer.Serialize(new { message = new { role = "assistant", content = answer }, done = true }));
        }
        private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }
}
