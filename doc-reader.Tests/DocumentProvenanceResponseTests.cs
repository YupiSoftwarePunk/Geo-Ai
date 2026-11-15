using System.Net;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using Xunit;
using Document = doc_reader.Domain.Entities.Document;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class DocumentProvenanceResponseTests
{
    [Fact]
    public void ContextReportsOnlyIncludedFragmentsAndMarksTruncatedText()
    {
        var reference = Reference(Guid.NewGuid());
        var context = ConversationContextBuilder.Build("rules", "question", [],
            [new("a.pdf", new string('x', 10000), reference), new("b.pdf", "not included", Reference(Guid.NewGuid()))], 768, 64, 32);
        var included = Assert.Single(context.Fragments);
        Assert.Equal(reference.ChunkId, included.ChunkId);
        Assert.True(included.IsTruncated);
        Assert.Equal(new[] { "a.pdf" }, context.Sources);
        Assert.True(ConversationContextBuilder.Estimate(context.Messages) + 64 + 32 <= 768);
        using var data = JsonDocument.Parse(context.Messages[^1].Content);
        Assert.Equal(3, data.RootElement.GetProperty("retrievedDocuments")[0].GetProperty("page").GetInt32());
    }

    [Fact]
    public void LiveLinksRejectForeignOrWrongVersionFragments()
    {
        var id = Guid.NewGuid(); var reference = Reference(id);
        SourceDocument[] corpus = [new("a.pdf", "text", id, reference.ContentHash, ExtractionKey: reference.ExtractionKey)];
        Assert.Single(Assert.Single(DocumentLinks.FromSources(["a.pdf"], corpus, [reference])).Fragments);
        foreach (var invalid in new[] { reference with { DocumentId = Guid.NewGuid() }, reference with { ContentHash = new string('c', 64) }, reference with { Page = 0 } })
            Assert.Throws<ResourceAccessDeniedException>(() => DocumentLinks.FromSources(["a.pdf"], corpus, [invalid]));
    }

    [Theory]
    [InlineData("query")]
    [InlineData("chat")]
    [InlineData("stream")]
    [InlineData("agent")]
    public async Task HttpReturnsIncludedCoordinatesAndChatHistoryPreservesThem(string channel)
    {
        using var pdf = new PdfFixture();
        var snapshot = await pdf.ReadAsync();
        Assert.Equal(3, Assert.Single(snapshot.Fragments).Page);
        var row = new Document { RelativePath = "PRIVATE_FOLDER/a.pdf" }; snapshot.ApplyTo(row);
        var catalog = new Catalog(row);
        using var model = new ConversationContextTests.Model();
        using var vectors = new QdrantClient(new QdrantGrpcClient(new ConcurrentGenerationTests.VectorInvoker()));
        var options = BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath()) with { Vector = new("provenance-response", 4) };
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(options), model, new Scope(), vectors);
        // A successful HTTP request requires the registered version to have been indexed beforehand.
        var indexed = await SourceDocumentReader.ReadAsync(row, Guid.NewGuid(), catalog, new Reader(snapshot), default);
        Assert.NotNull(indexed);
        await pipeline.IndexAsync(indexed, _ => Task.CompletedTask, default);
        var agent = new InferenceErrorHttpTests.AgentStore();
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddSingleton<IAnswerGenerator>(pipeline); services.AddSingleton<IAgentAnswerGenerator>(pipeline);
            services.AddSingleton<IAgentMessageStore>(agent);
            services.AddSingleton<IDocumentCatalogStore>(catalog); services.AddSingleton<IDocumentContentReader>(new Reader(snapshot));
            services.AddSingleton<IAgentDocumentStore>(new AgentDocuments(row));
            services.AddScoped<IDocumentLibrary, FileDocumentLibrary>(); services.AddScoped<IAgentDocumentLibrary, AgentDocumentLibrary>();
        });
        await host.LoginAsync("user");
        var chatId = channel == "agent" ? agent.Conversation.Chat.Id : (await host.CreateChatAsync()).Id;
        var path = channel == "query" ? "/query" : $"/api/{(channel == "agent" ? "agent-chats" : "chats")}/{chatId}/messages";
        if (channel == "stream") host.Client.DefaultRequestHeaders.Accept.ParseAdd("application/x-ndjson");
        using var response = await host.SendAsync(HttpMethod.Post, path, """{"prompt":"question","useDocuments":true}""");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(channel == "stream" ? text.Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1] : text);
        var payload = channel == "stream" ? body.RootElement.GetProperty("message") : body.RootElement;
        var link = Assert.Single(payload.GetProperty("documentLinks").EnumerateArray());
        var fragment = Assert.Single(link.GetProperty("fragments").EnumerateArray());
        Assert.Equal(row.Fragments.Single().Id, fragment.GetProperty("fragmentId").GetGuid());
        Assert.Equal(3, fragment.GetProperty("page").GetInt32());
        Assert.Equal(JsonValueKind.Null, fragment.GetProperty("section").ValueKind);
        var url = link.GetProperty("downloadUrl").GetString()!;
        var uri = new Uri("http://localhost" + url);
        Assert.Equal($"/api/documents/{row.Id}/download", uri.AbsolutePath);
        var parameters = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
        Assert.Equal(row.ContentHash, parameters["contentHash"].ToString());
        Assert.Equal(row.ExtractionKey, parameters["extractionKey"].ToString());
        Assert.DoesNotContain("PRIVATE_FOLDER", text);
        if (channel == "query") return;
        var messages = channel == "agent" ? agent.Messages : host.State.Messages;
        Assert.Single(Assert.Single(messages, message => message.Role == ChatMessageRole.Assistant).SourceFragments);
        if (channel == "agent") return;
        host.Client.DefaultRequestHeaders.Accept.Clear();
        using var history = await host.SendAsync(HttpMethod.Get, $"/api/chats/{chatId}/messages");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        using var saved = JsonDocument.Parse(await history.Content.ReadAsStringAsync());
        var savedFragment = saved.RootElement.EnumerateArray().Single(message => message.GetProperty("role").GetString() == "assistant")
            .GetProperty("documentLinks")[0].GetProperty("fragments")[0];
        Assert.Equal(fragment.GetProperty("chunkId").GetGuid(), savedFragment.GetProperty("chunkId").GetGuid());
        Assert.Equal(3, savedFragment.GetProperty("page").GetInt32());
        row.ContentHash = new string('c', 64);
        using var changed = await host.SendAsync(HttpMethod.Get, $"/api/chats/{chatId}/messages");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        using var stale = JsonDocument.Parse(await changed.Content.ReadAsStringAsync());
        Assert.All(stale.RootElement.EnumerateArray(), message => Assert.Empty(message.GetProperty("documentLinks")[0].GetProperty("fragments").EnumerateArray()));
        catalog.Revoked = true;
        using var denied = await host.SendAsync(HttpMethod.Get, $"/api/chats/{chatId}/messages");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    private sealed class PdfFixture : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("geo-ai-pdf-citation-");

        public async Task<DocumentContentSnapshot> ReadAsync()
        {
            var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
            builder.AddPage(200, 200);
            builder.AddPage(200, 200);
            builder.AddPage(200, 200).AddText("evidence", 12, new UglyToad.PdfPig.Core.PdfPoint(20, 100), font);
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "a.pdf"), builder.Build());
            var options = BackendOptions.Read(new ConfigurationBuilder().Build(), directory.FullName) with
            { Storage = new(directory.FullName, directory.FullName) };
            return await new DocumentContentReader(options, settings: TestDocumentLimits.Settings).ReadAsync("a.pdf", default);
        }

        public void Dispose() => directory.Delete(recursive: true);
    }

    internal static DocumentFragmentReference Reference(Guid id) => new(id, Guid.NewGuid(), Guid.NewGuid(), 0, 3, "Раздел",
        new string('a', 64), new string('b', 64), DateTime.UtcNow);
    private sealed class Scope : IDocumentScopeValidator { public Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask; }
    private sealed class Catalog(Document row) : EmptyDocumentCatalogStore
    {
        internal bool Revoked;
        public override Task<IReadOnlyList<Document>> ReadableAsync(Guid userId, CancellationToken token) => Task.FromResult<IReadOnlyList<Document>>([row]);
        public override Task ValidateAsync(Guid userId, IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask;
        public override Task<IReadOnlyList<DocumentFragment>> ReadFragmentsAsync(Guid userId, Guid documentId, CancellationToken token) => Task.FromResult<IReadOnlyList<DocumentFragment>>(row.Fragments.ToArray());
        public override Task<IReadOnlyList<Document>> ReadReferenceDocumentsAsync(Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken token) => Task.FromResult<IReadOnlyList<Document>>(Revoked ? [] : [row]);
    }
    private sealed class Reader(DocumentContentSnapshot snapshot) : IDocumentContentReader { public Task<DocumentContentSnapshot> ReadAsync(string path, CancellationToken token) => Task.FromResult(snapshot); }
    private sealed class AgentDocuments(Document row) : IAgentDocumentStore
    {
        public Task<IReadOnlyList<Document>> ReadableAsync(Guid userId, Guid versionId, CancellationToken token) => Task.FromResult<IReadOnlyList<Document>>([row]);
        public Task EnsureReadableAsync(Guid userId, Guid versionId, IReadOnlyCollection<Guid> ids, CancellationToken token) => Task.CompletedTask;
        public Task ValidateAsync(Guid userId, Guid versionId, IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask;
    }
}
