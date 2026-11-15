using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Qdrant.Client;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresAgentSearchIsolationTests
{
    [PostgreSqlFact]
    public async Task SameQuestionUsesOnlySelectedAgentSourcesAndCurrentDocumentAcl()
    {
        await using var isolated = await Database.CreateAsync();
        var admin = new AppUser { Username = "admin", NormalizedUsername = "ADMIN", Role = "admin" };
        var reader = new AppUser { Username = "reader", NormalizedUsername = "READER", Role = "user" };
        var outsider = new AppUser { Username = "outsider", NormalizedUsername = "OUTSIDER", Role = "user" };
        var firstSource = new KnowledgeSource { Name = "first", UpdatedByUserId = admin.Id };
        var secondSource = new KnowledgeSource { Name = "second", UpdatedByUserId = admin.Id };
        var first = new Agent(); var second = new Agent();
        AgentVersion Version(Agent agent, KnowledgeSource source) => new()
        {
            AgentId = agent.Id,
            Number = 1,
            Name = "agent",
            Model = "local",
            ResponseFormat = "text",
            Status = AgentState.Active,
            UpdatedByUserId = admin.Id,
            KnowledgeSources = [new() { KnowledgeSourceId = source.Id }]
        };
        var firstVersion = Version(first, firstSource); var secondVersion = Version(second, secondSource);
        Document MakeDocument(string name, char hash, KnowledgeSource source, Guid user) => new()
        {
            OwnerId = admin.Id,
            RelativePath = name,
            ContentHash = new string(hash, 64),
            Users = [new() { UserId = user }],
            KnowledgeSources = [new() { KnowledgeSourceId = source.Id }]
        };
        var docA = MakeDocument("a.txt", 'a', firstSource, reader.Id);
        var docB = MakeDocument("b.txt", 'b', secondSource, reader.Id);
        var hidden = MakeDocument("hidden.txt", 'c', firstSource, outsider.Id);
        await using var db = isolated.CreateContext();
        await db.Database.MigrateAsync();
        db.AddRange(admin, reader, outsider, firstSource, secondSource, first, second, firstVersion, secondVersion, docA, docB, hidden);
        await db.SaveChangesAsync();

        var store = new EfAgentDocumentStore(db);
        var scopeA = await store.ReadableAsync(reader.Id, firstVersion.Id, default);
        var scopeB = await store.ReadableAsync(reader.Id, secondVersion.Id, default);
        Assert.Equal(docA.Id, Assert.Single(scopeA).Id);
        Assert.Equal(docB.Id, Assert.Single(scopeB).Id);
        Assert.Empty(await store.ReadableAsync(outsider.Id, secondVersion.Id, default));
        SourceDocument ToSource(Document row, string text, Guid user) => new(row.RelativePath, text, row.Id, row.ContentHash, row.AccessVersion,
            user, [new(text, 0)], IndexAccess: DocumentIndexAccessSnapshot.From(row));
        var a = ToSource(Assert.Single(scopeA), "FIRST_AGENT_EVIDENCE порода", reader.Id);
        var b = ToSource(Assert.Single(scopeB), "SECOND_AGENT_EVIDENCE порода", reader.Id);
        var forbidden = ToSource(Assert.Single(await store.ReadableAsync(outsider.Id, firstVersion.Id, default)), "HIDDEN_DOCUMENT_SECRET порода", outsider.Id);
        var options = BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath()) with
        {
            Vector = new("agent-scope-" + Guid.NewGuid().ToString("N"), 4),
            Endpoints = BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath()).Endpoints with
            { QdrantHost = "127.0.0.1", QdrantGrpcPort = int.Parse(Environment.GetEnvironmentVariable("GEO_AI_TEST_QDRANT_GRPC_PORT")!) }
        };
        using var vectors = new QdrantClient(options.Endpoints.QdrantHost, options.Endpoints.QdrantGrpcPort);
        using var model = new GenerationAccessTests.SyntheticModel();
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(options), model, new Scope(), vectors);
        try
        {
            await pipeline.IndexAsync(a, token => store.ValidateAsync(reader.Id, firstVersion.Id, [a], token), default);
            await pipeline.IndexAsync(b, token => store.ValidateAsync(reader.Id, secondVersion.Id, [b], token), default);
            await pipeline.IndexAsync(forbidden, token => store.ValidateAsync(outsider.Id, firstVersion.Id, [forbidden], token), default);
            var settings = new AgentGenerationSettings("local", "rules", "text", 4096, null, 512);
            foreach (var mode in new[] { "semantic", "fulltext", "hybrid" })
                foreach (var reranker in new[] { "none", "lexical" })
                {
                    var search = new RagPipeline(TestInferenceLimits.WithIndexing(options with { Rag = options.Rag with { SearchMode = mode, Reranker = reranker } }), model, new Scope(), vectors);
                    var answerA = await search.AnswerForAgentAsync(settings, "порода", [], true, [a], token => store.ValidateAsync(reader.Id, firstVersion.Id, [a], token), default);
                    Assert.Equal(new[] { "a.txt" }, answerA.Sources);
                    Assert.Contains("FIRST_AGENT_EVIDENCE", model.Prompts[^1]);
                    Assert.DoesNotContain("SECOND_AGENT_EVIDENCE", model.Prompts[^1]);
                    Assert.DoesNotContain("HIDDEN_DOCUMENT_SECRET", model.Prompts[^1]);
                    Assert.DoesNotContain("hidden.txt", model.Prompts[^1]);
                    Assert.Single(answerA.Fragments);
                    var answerB = await search.AnswerForAgentAsync(settings, "порода", [], true, [b], token => store.ValidateAsync(reader.Id, secondVersion.Id, [b], token), default);
                    Assert.Equal(new[] { "b.txt" }, answerB.Sources);
                    Assert.Contains("SECOND_AGENT_EVIDENCE", model.Prompts[^1]);
                    Assert.DoesNotContain("FIRST_AGENT_EVIDENCE", model.Prompts[^1]);
                    Assert.DoesNotContain("HIDDEN_DOCUMENT_SECRET", model.Prompts[^1]);
                    Assert.Single(answerB.Fragments);
                }
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => store.ValidateAsync(reader.Id, secondVersion.Id, [a], default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => store.ValidateAsync(outsider.Id, firstVersion.Id, [a], default));
        }
        finally
        {
            if (await vectors.CollectionExistsAsync(options.Vector.Collection)) await vectors.DeleteCollectionAsync(options.Vector.Collection);
        }
    }

    private sealed class Scope : IDocumentScopeValidator
    {
        public Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask;
    }
}
