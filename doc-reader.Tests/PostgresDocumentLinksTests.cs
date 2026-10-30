using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Documents;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDocumentLinksTests
{
    [PostgreSqlFact] public Task UserSourcesAndRevocation() => VerifyAsync("user");
    [PostgreSqlFact] public Task HeadSourcesAndRevocation() => VerifyAsync("department_head");
    [PostgreSqlFact] public Task KnowledgeAdminSourcesAndRevocation() => VerifyAsync("knowledge_admin");
    [PostgreSqlFact] public Task AdminSourcesAndOwnHistoryOnly() => VerifyAsync("admin");
    [PostgreSqlFact] public Task AuditorCannotReadSources() => VerifyAsync("auditor");

    private static async Task VerifyAsync(string role)
    {
        await using var isolated = await Database.CreateAsync();
        var actor = User("reader", role);
        var owner = User("owner", "user");
        var first = Doc(owner.Id, "PRIVATE_TEAM_A/report.txt", "FIRST_PRIVATE_CONTENT");
        var second = Doc(owner.Id, "PRIVATE_TEAM_B/report.txt", "SECOND_ALLOWED_CONTENT");
        var hidden = Doc(owner.Id, "PRIVATE_UNASSIGNED.txt", "UNASSIGNED_CONTENT");
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync();
            database.Users.AddRange(actor, owner);
            database.Documents.AddRange(first, second, hidden);
            database.DocumentUserAccess.AddRange(new() { DocumentId = first.Id, UserId = actor.Id }, new() { DocumentId = second.Id, UserId = actor.Id });
            database.DepartmentSharedDocuments.AddRange(new() { DocumentId = first.Id }, new() { DocumentId = second.Id });
            await database.SaveChangesAsync();
        }
        await using var host = await TestHost.StartAsync(failGeneration: false, configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IChatStore, EfChatStore>();
            services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
            services.AddScoped<IDocumentLibrary, FileDocumentLibrary>();
        });
        var root = host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot;
        foreach (var (document, text) in new[] { (first, "FIRST_PRIVATE_CONTENT"), (second, "SECOND_ALLOWED_CONTENT"), (hidden, "UNASSIGNED_CONTENT") })
        {
            var path = Path.Combine(root, document.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, text);
        }
        using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"reader","password":"LINKS_TEST_PASSWORD"}""");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var query = await host.SendAsync(HttpMethod.Post, "/query", """{"prompt":"question","useDocuments":true}""");
        if (role == "auditor")
        {
            Assert.Equal(HttpStatusCode.Forbidden, query.StatusCode);
            Assert.Equal(0, host.Generator.Calls);
            return;
        }
        Assert.Equal(HttpStatusCode.OK, query.StatusCode);
        var answer = (await query.Content.ReadFromJsonAsync<QueryResponse>())!;
        Assert.Equal(new[] { "report.txt", "report.txt" }, answer.Sources);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), answer.DocumentLinks.Select(link => link.DocumentId).Order());
        Assert.All(answer.DocumentLinks, link => Assert.Equal("report.txt", link.FileName));
        foreach (var link in answer.DocumentLinks)
        {
            Assert.Equal($"/api/documents/{link.DocumentId}/download", link.DownloadUrl);
            using var file = await host.SendAsync(HttpMethod.Get, link.DownloadUrl);
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
            Assert.Equal(link.DocumentId == first.Id ? "FIRST_PRIVATE_CONTENT" : "SECOND_ALLOWED_CONTENT", await file.Content.ReadAsStringAsync());
        }
        var schema = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        HttpContractSchema.AssertValid(HttpContractSchema.BuildSchema(schema,
            schema["paths"]!["/query"]!["post"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!), JsonNode.Parse(await query.Content.ReadAsStringAsync()));
        Assert.DoesNotContain("PRIVATE_TEAM", await query.Content.ReadAsStringAsync());
        Assert.DoesNotContain("UNASSIGNED", await query.Content.ReadAsStringAsync());

        using var created = await host.SendAsync(HttpMethod.Post, "/api/chats", """{"title":"safe links"}""");
        var chat = (await created.Content.ReadFromJsonAsync<ChatSummaryResponse>())!;
        using var sent = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", """{"prompt":"question","useDocuments":true}""");
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(2, (await sent.Content.ReadFromJsonAsync<ChatMessageResponse>())!.DocumentLinks.Count);
        using var continued = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", """{"prompt":"follow-up","useDocuments":false}""");
        Assert.Equal(HttpStatusCode.OK, continued.StatusCode);
        var inherited = (await continued.Content.ReadFromJsonAsync<ChatMessageResponse>())!;
        Assert.Empty(inherited.Sources);
        Assert.Equal(2, inherited.DocumentLinks.Count);

        var ordinary = $"/api/chats/{chat.Id}/messages";
        var alternate = $"/api/users/{actor.Id}/chats/{chat.Id}/messages";
        using var history = await host.SendAsync(HttpMethod.Get, ordinary);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        var messages = (await history.Content.ReadFromJsonAsync<ChatMessageResponse[]>())!;
        Assert.Equal(4, messages.Length);
        Assert.All(messages, message => Assert.Equal(2, message.DocumentLinks.Count));
        Assert.DoesNotContain("PRIVATE_TEAM", await history.Content.ReadAsStringAsync());
        using var alternative = await host.SendAsync(HttpMethod.Get, alternate);
        Assert.Equal(role == "admin" ? HttpStatusCode.OK : HttpStatusCode.Forbidden, alternative.StatusCode);
        if (role == "admin") Assert.All((await alternative.Content.ReadFromJsonAsync<ChatMessageResponse[]>())!, message => Assert.Equal(2, message.DocumentLinks.Count));

        await using (var database = isolated.CreateContext())
            await database.DocumentUserAccess.Where(access => access.DocumentId == first.Id).ExecuteDeleteAsync();
        using var revokedHistory = await host.SendAsync(HttpMethod.Get, ordinary);
        Assert.Equal(HttpStatusCode.Forbidden, revokedHistory.StatusCode);
        Assert.DoesNotContain("FIRST_PRIVATE", await revokedHistory.Content.ReadAsStringAsync());
        if (role == "admin")
        {
            using var revokedAlternative = await host.SendAsync(HttpMethod.Get, alternate);
            Assert.Equal(HttpStatusCode.Forbidden, revokedAlternative.StatusCode);
        }
        using var savedLink = await host.SendAsync(HttpMethod.Get, answer.DocumentLinks.Single(link => link.DocumentId == first.Id).DownloadUrl);
        Assert.Equal(HttpStatusCode.NotFound, savedLink.StatusCode);
        Assert.DoesNotContain("FIRST_PRIVATE", await savedLink.Content.ReadAsStringAsync());
        using var remaining = await host.SendAsync(HttpMethod.Post, "/query", """{"prompt":"question","useDocuments":true}""");
        Assert.Equal(HttpStatusCode.OK, remaining.StatusCode);
        Assert.Equal(second.Id, Assert.Single((await remaining.Content.ReadFromJsonAsync<QueryResponse>())!.DocumentLinks).DocumentId);
        Assert.DoesNotContain(host.Generator.Documents, document => document.DocumentId == first.Id || document.DocumentId == hidden.Id);
    }

    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "LINKS_TEST_PASSWORD");
        return user;
    }
    private static Document Doc(Guid owner, string path, string text) => new()
    {
        OwnerId = owner,
        RelativePath = path,
        ContentHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))
    };
}
