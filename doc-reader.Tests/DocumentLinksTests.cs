using System.Net;
using System.Net.Http.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Documents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Xunit;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class DocumentLinksTests
{
    [Fact]
    public void EqualFileNamesNeverMergeDifferentDocumentIdentities()
    {
        SourceDocument[] documents = [new("team-a/report.txt", "a", Guid.NewGuid()), new("team-b/report.txt", "b", Guid.NewGuid())];
        var links = DocumentLinks.FromSources(documents.Select(document => document.Source).ToArray(), documents);
        Assert.Equal(2, links.Count);
        Assert.Equal(2, links.Select(link => link.DocumentId).Distinct().Count());
        Assert.All(links, link => { Assert.Equal("report.txt", link.FileName); Assert.Equal("", link.DownloadUrl); });
    }

    [Fact]
    public void InventedOrAmbiguousSourcesCannotCreateDocumentLinks()
    {
        SourceDocument[] documents = [new("report.txt", "a", Guid.NewGuid()), new("report.txt", "b", Guid.NewGuid())];
        Assert.Throws<ResourceAccessDeniedException>(() => DocumentLinks.FromSources(["report.txt"], documents));
        Assert.Throws<ResourceAccessDeniedException>(() => DocumentLinks.FromSources(["https://outside.invalid/file"], documents));
        Assert.Throws<ResourceAccessDeniedException>(() => DocumentLinks.FromSources(["report.txt"], [new("report.txt", "a", Guid.Empty)]));
        Assert.Empty(DocumentLinks.FromSources(["report.txt"], [new("report.txt", "unregistered")]));
    }

    [Fact]
    public async Task HistoryUsesOneMetadataQueryAndIncludesInheritedDependenciesWithoutReadingFiles()
    {
        var store = new References();
        var document = new Document { RelativePath = "PRIVATE_FOLDER/report.txt" };
        store.Rows.Add(document);
        var library = Library(store);
        var cited = Message(1, document.Id, document.RelativePath);
        var inherited = Message(2, document.Id);
        var links = await library.GetDocumentLinksAsync([cited, inherited], default);
        Assert.Equal(1, store.Reads);
        Assert.Equal(document.Id, Assert.Single(links[1]).DocumentId);
        Assert.Equal(document.Id, Assert.Single(links[2]).DocumentId);
        Assert.All(links.Values.SelectMany(value => value), link => Assert.Equal("report.txt", link.FileName));
    }

    [Fact]
    public async Task RevokedOrUnverifiableHistoryIsRejectedAndExcludedFromModelContext()
    {
        var store = new References();
        var document = new Document { RelativePath = "team/report.txt" };
        store.Rows.Add(document);
        var library = Library(store);
        var message = Message(1, document.Id, "different-team/report.txt");
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => library.GetDocumentLinksAsync([message], default));
        Assert.Empty(await library.FilterHistoryAsync([message], default));
        message.Sources = [document.RelativePath];
        store.Rows.Clear();
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => library.GetDocumentLinksAsync([message], default));
        Assert.Empty(await library.FilterHistoryAsync([message], default));
        message.DocumentAccessTracked = false;
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => library.GetDocumentLinksAsync([message], default));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => library.GetDocumentLinksAsync([Message(3, Guid.Empty)], default));
    }

    [Fact]
    public async Task HttpQuerySendAndBothHistoryRoutesHaveServerGeneratedLinks()
    {
        SourceDocument[] documents = [new("PRIVATE_A/report.txt", "first", Guid.NewGuid()), new("PRIVATE_B/report.txt", "second", Guid.NewGuid())];
        await using var host = await TestHost.StartAsync(failGeneration: false, configureServices: services =>
            services.AddSingleton<IDocumentLibrary>(new ApplicationServicesTests.FakeDocuments { Documents = documents }));
        await host.LoginAsync();
        host.Client.DefaultRequestHeaders.Host = "untrusted.invalid";
        using var query = await host.SendAsync(HttpMethod.Post, "/query", """{"prompt":"question","useDocuments":true}""");
        Assert.Equal(HttpStatusCode.OK, query.StatusCode);
        var result = (await query.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal(new[] { "report.txt", "report.txt" }, result.Sources);
        Assert.Equal(2, result.DocumentLinks.Count);
        foreach (var link in result.DocumentLinks) Assert.Equal($"/api/documents/{link.DocumentId}/download", link.DownloadUrl);
        Assert.DoesNotContain("PRIVATE_", await query.Content.ReadAsStringAsync());
        var chat = await host.CreateChatAsync();
        using var sent = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", """{"prompt":"question","useDocuments":true}""");
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(2, (await sent.Content.ReadFromJsonAsync<ChatMessageResponse>())!.DocumentLinks.Count);
        foreach (var path in new[] { $"/api/chats/{chat.Id}/messages", $"/api/users/{host.State.UserId}/chats/{chat.Id}/messages" })
        {
            using var history = await host.SendAsync(HttpMethod.Get, path);
            Assert.Equal(HttpStatusCode.OK, history.StatusCode);
            var messages = (await history.Content.ReadFromJsonAsync<ChatMessageResponse[]>())!;
            Assert.All(messages, message => Assert.Equal(2, message.DocumentLinks.Count));
            Assert.All(messages.SelectMany(message => message.DocumentLinks), link => Assert.Equal($"/api/documents/{link.DocumentId}/download", link.DownloadUrl));
            Assert.DoesNotContain("PRIVATE_", await history.Content.ReadAsStringAsync());
        }
        var server = (TestServer)host.Services.GetRequiredService<IServer>();
        var prefixed = await server.SendAsync(context =>
        {
            context.Request.Method = "GET";
            context.Request.PathBase = "/geo-ai";
            context.Request.Path = $"/api/chats/{chat.Id}/messages";
            context.Request.Headers.Cookie = host.CookieHeader;
        });
        Assert.Equal(200, prefixed.Response.StatusCode);
        if (prefixed.Response.Body.CanSeek) prefixed.Response.Body.Position = 0;
        using var reader = new StreamReader(prefixed.Response.Body);
        var json = System.Text.Json.Nodes.JsonNode.Parse(await reader.ReadToEndAsync())!;
        foreach (var message in json.AsArray())
            foreach (var link in message!["documentLinks"]!.AsArray())
                Assert.Equal($"/geo-ai/api/documents/{link!["documentId"]!.GetValue<string>()}/download", link["downloadUrl"]!.GetValue<string>());
    }

    private static FileDocumentLibrary Library(References store) => new(store, new NoFiles(), new CurrentUser());
    private static ChatMessage Message(long id, Guid documentId, params string[] sources) => new()
    {
        Id = id,
        DocumentAccessTracked = true,
        Sources = sources,
        Status = ChatMessageStatus.Completed,
        DocumentReferences = [new() { MessageId = id, DocumentId = documentId }]
    };
    private sealed class CurrentUser : ICurrentUser { public Guid UserId { get; } = Guid.NewGuid(); public Guid SessionId => Guid.Empty; }
    private sealed class References : EmptyDocumentCatalogStore
    {
        internal List<Document> Rows { get; } = [];
        internal int Reads { get; private set; }
        public override Task<IReadOnlyList<Document>> ReadReferenceDocumentsAsync(Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken token)
        { Reads++; return Task.FromResult<IReadOnlyList<Document>>(Rows.Where(row => ids.Contains(row.Id)).ToArray()); }
    }
    private sealed class NoFiles : IDocumentContentReader
    {
        public Task<DocumentContentSnapshot> ReadAsync(string relativePath, CancellationToken token) => throw new InvalidOperationException("History must not read or parse source files.");
    }
}
