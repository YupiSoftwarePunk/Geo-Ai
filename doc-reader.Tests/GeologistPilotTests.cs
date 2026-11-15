using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qdrant.Client;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

// Opt-in only: regular CI must not silently start a model or external services.
public sealed class GeologistPilotFactAttribute : FactAttribute
{
    public GeologistPilotFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GEO_AI_BE30_PILOT") != "1")
            Skip = "Explicit BE-30 runtime opt-in required.";
    }
}

public sealed class GeologistPilotTests
{
    [GeologistPilotFact]
    [Trait("Category", "BE30Runtime")]
    public async Task RealModelRunsChatRetrievalCalculationAndDraftOnSyntheticFiles()
    {
        var profilePath = Environment.GetEnvironmentVariable("GEO_AI_RAG_EVALUATION_PROFILE") ?? throw new InvalidOperationException("A runtime evaluation profile is required.");
        var profile = JsonSerializer.Deserialize<RagEvaluationRunner.Profile>(await File.ReadAllTextAsync(profilePath))!;
        if (profile.Mode != "runtime" || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GEO_AI_TEST_POSTGRES")) ||
            !int.TryParse(Environment.GetEnvironmentVariable("GEO_AI_TEST_QDRANT_GRPC_PORT"), out var port))
            throw new InvalidOperationException("The runtime profile, isolated PostgreSQL and Qdrant are required.");
        var collection = "be30-pilot-" + Guid.NewGuid().ToString("N");
        using var vectors = new QdrantClient("127.0.0.1", port);
        await using var isolated = await Database.CreateAsync();
        try
        {
            AppUser User(string name, string role)
            {
                var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
                user.PasswordHash = new UserPasswordHasher().Hash(user, "BE30_SYNTHETIC_PASSWORD"); return user;
            }
            var owner = User("pilot-owner", "admin"); var reader = User("pilot-reader", "user");
            Guid sourceId;
            await using (var db = isolated.CreateContext())
            {
                await db.Database.MigrateAsync(); db.Users.AddRange(owner, reader); await db.SaveChangesAsync();
                sourceId = (await new KnowledgeSourceService(new EfKnowledgeSourceStore(db)).SaveAsync(owner.Id, null, "be30-synthetic", "", true, [], [], "be30", default)).Id;
            }
            var baseRequest = PostgresAgentConfigurationTests.Request([reader.Id], [], [sourceId]);
            var model = baseRequest.Model with { Model = profile.Model, ContextTokens = profile.ContextTokens };
            AgentVersion geology;
            await using (var db = isolated.CreateContext())
            {
                var service = new AgentConfigurationService(new EfAgentConfigurationStore(db));
                geology = await service.SaveAsync(owner.Id, null, AgentProfileTemplates.Create("geologist", model, [sourceId], baseRequest.Access) with { Status = AgentStatus.Active, AllowedTools = ["sampling_analysis"] }, "be30", default);
            }
            Chat ChatFor(AgentVersion version) => new() { UserId = reader.Id, AgentId = version.AgentId, AgentVersionId = version.Id, Title = "BE30", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
            var generalChat = new Chat { UserId = reader.Id, Title = "BE30 general", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow }; var geologyChat = ChatFor(geology);
            await using (var db = isolated.CreateContext()) { db.Chats.AddRange(generalChat, geologyChat); await db.SaveChangesAsync(); }
            var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OLLAMA_URL"] = Environment.GetEnvironmentVariable("OLLAMA_URL"),
                ["OLLAMA_MODEL"] = profile.Model,
                ["OLLAMA_EMBEDDING_MODEL"] = profile.EmbeddingModel,
                ["OLLAMA_CONTEXT_LENGTH"] = profile.ContextTokens.ToString(),
                ["OLLAMA_REQUEST_TIMEOUT_SECONDS"] = profile.DeadlineSeconds.ToString(),
                ["RAG_VERIFY_EVIDENCE_RELEVANCE"] = profile.VerifyEvidenceRelevance ? "true" : "false"
            }).Build();
            ProbeGenerator? probe = null;
            await using var host = await Host.StartAsync(configureServices: services =>
            {
                services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>(); services.AddScoped<IChatStore, EfChatStore>();
                services.AddScoped<IAgentChatStore, EfAgentChatStore>(); services.AddScoped<IAgentMessageStore, EfAgentMessageStore>(); services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
                services.AddScoped<ISamplingContextStore, EfSamplingContextStore>(); services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>(); services.AddScoped<IAgentDocumentStore, EfAgentDocumentStore>();
                services.AddScoped<IDocumentLibrary, FileDocumentLibrary>(); services.AddSingleton(new GeologicalDraftLimits(3, 100, 100000));
                services.AddScoped(provider => new SamplingAnalysisService(provider.GetRequiredService<IDocumentCatalogStore>(), 10, 100000));
                services.AddSingleton<IDocumentContentReader>(provider => new DocumentContentReader(provider.GetRequiredService<BackendOptions>() with
                { Extraction = new DocumentExtractionOptions { Csv = new CsvExtractionOptions { MaxBytes = 10000, MaxRows = 20, MaxColumns = 10, MaxCells = 200, Delimiter = ';', HeaderRow = 1 } } }, settings: TestDocumentLimits.Settings));
                services.AddSingleton(provider =>
                {
                    var options = BackendOptions.Read(settings, provider.GetRequiredService<BackendOptions>().Storage.DocumentRoot);
                    options = options with { Vector = new(collection, profile.Dimensions), Endpoints = options.Endpoints with { QdrantHost = "127.0.0.1", QdrantGrpcPort = port }, Rag = new(profile.ChunkSize, profile.Overlap, 1, profile.TopK, 1) { MinScore = profile.MinScore, SearchMode = profile.SearchMode, Reranker = profile.Reranker, VerifyEvidenceRelevance = profile.VerifyEvidenceRelevance } };
                    return new RagPipeline(TestInferenceLimits.WithIndexing(options), provider.GetRequiredService<IDocumentScopeValidator>());
                });
                services.AddSingleton<IAgentAnswerGenerator>(provider => probe = new ProbeGenerator(provider.GetRequiredService<RagPipeline>()));
                services.AddSingleton<IAnswerGenerator>(provider => provider.GetRequiredService<RagPipeline>());
                services.AddSingleton<IGeologicalDraftSummarizer>(provider => provider.GetRequiredService<RagPipeline>());
            });
            var root = host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot;
            await File.WriteAllTextAsync(Path.Combine(root, "reserves.txt"), "Запасы: 10 т");
            await File.WriteAllTextAsync(Path.Combine(root, "sampling.csv"), "Начало (м);Конец (м);Содержание (%);Скважина\n0;1;2,5;К-1\n2;3;9,5;К-1");
            Document Document(string path) => new() { OwnerId = owner.Id, RelativePath = path, Users = [new() { UserId = reader.Id }], KnowledgeSources = [new() { KnowledgeSourceId = sourceId }] };
            var report = Document("reserves.txt"); var table = Document("sampling.csv");
            var content = host.Services.GetRequiredService<IDocumentContentReader>();
            (await content.ReadAsync(report.RelativePath, default)).ApplyTo(report); (await content.ReadAsync(table.RelativePath, default)).ApplyTo(table);
            await using (var db = isolated.CreateContext()) { db.Documents.AddRange(report, table); await db.SaveChangesAsync(); }
            using (var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"pilot-reader","password":"BE30_SYNTHETIC_PASSWORD"}""")) Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            await using (var db = isolated.CreateContext())
            {
                var catalog = new EfDocumentCatalogStore(db);
                var rows = await catalog.ReadableAsync(reader.Id, default);
                Assert.Equal(2, rows.Count);
                foreach (var row in rows.Where(row => row.Id == report.Id || row.Id == table.Id))
                {
                    var source = await SourceDocumentReader.ReadAsync(row, reader.Id, catalog, content, default);
                    Assert.NotNull(source);
                    await host.Services.GetRequiredService<RagPipeline>().IndexAsync(source, token => catalog.ValidateAsync(reader.Id, [source], token), default);
                }
            }
            using (var response = await host.SendAsync(HttpMethod.Post, $"/api/chats/{generalChat.Id}/messages", """{"prompt":"Здравствуйте","useDocuments":false}"""))
                Assert.True(response.StatusCode == HttpStatusCode.OK, (await response.Content.ReadAsStringAsync()) + " generator error: " + probe?.ErrorType);
            using (var response = await host.SendAsync(HttpMethod.Post, $"/api/agent-chats/{geologyChat.Id}/messages", """{"prompt":"Каковы запасы?","useDocuments":true}"""))
            {
                Assert.True(response.StatusCode == HttpStatusCode.OK, (await response.Content.ReadAsStringAsync()) + " generator error: " + probe?.ErrorType);
                var answer = (await response.Content.ReadFromJsonAsync<ChatMessageResponse>())!;
                Assert.Contains("10 т", answer.Content); Assert.Contains(answer.DocumentLinks, link => link.DocumentId == report.Id);
            }
            var sampling = new SamplingAnalysisRequest(table.Id, table.ContentHash, "csv-1", 1, 2, 3, 4, [2, 3], "м", "%", "ru-RU", 2, 0, 8);
            using (var response = await host.SendAsync(HttpMethod.Post, $"/api/agent-chats/{geologyChat.Id}/tools/sampling_analysis", JsonSerializer.Serialize(new { confirmed = true, arguments = sampling }, new JsonSerializerOptions(JsonSerializerDefaults.Web))))
            {
                Assert.True(response.StatusCode == HttpStatusCode.OK, (await response.Content.ReadAsStringAsync()) + " generator error: " + probe?.ErrorType);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Equal(7m, json.RootElement.GetProperty("result").GetProperty("comparison").GetProperty("difference").GetDecimal());
            }
            using (var response = await host.SendAsync(HttpMethod.Post, $"/api/agent-chats/{geologyChat.Id}/geological-drafts", JsonSerializer.Serialize(new { goal = "report", documentIds = new[] { report.Id, table.Id }, includeSamplingAnalysis = true })))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var draft = (await response.Content.ReadFromJsonAsync<GeologicalDraft>())!;
                Assert.Equal(7m, draft.SamplingAnalysis!.Comparison!.Difference);
                Assert.Contains(draft.Sections, section => section.Title == "Координаты" && section.Placeholder != null);
                Assert.Contains(draft.Sections.SelectMany(section => section.Statements), statement => statement.Citation.DocumentId == report.Id && statement.Citation.ContentHash == report.ContentHash);
            }
        }
        finally
        {
            if (await vectors.CollectionExistsAsync(collection)) await vectors.DeleteCollectionAsync(collection);
        }
    }

    private sealed class ProbeGenerator(IAgentAnswerGenerator inner) : IAgentAnswerGenerator
    {
        public string? ErrorType { get; private set; }
        public async Task<ChatAnswer> AnswerForAgentAsync(AgentGenerationSettings settings, string prompt, IReadOnlyList<ConversationTurn> history,
            bool useDocuments, IReadOnlyList<SourceDocument> documents, Func<CancellationToken, Task> validateAccess, CancellationToken token)
        {
            try { return await inner.AnswerForAgentAsync(settings, prompt, history, useDocuments, documents, validateAccess, token); }
            catch (Exception error) { ErrorType = error.GetType().Name; throw; }
        }
    }
}
