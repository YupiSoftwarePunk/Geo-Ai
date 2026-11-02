using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresChatLifecycleTests
{
    [PostgreSqlFact] public Task OrdinaryHistorySurvivesNewHostAndDeletionRemovesOnlyOwnedConversation() => VerifyAsync(false);
    [PostgreSqlFact] public Task AgentHistoryKeepsPinnedVersionAcrossNewHostAndDeletion() => VerifyAsync(true);

    private static async Task VerifyAsync(bool agent)
    {
        await using var isolated = await Database.CreateAsync();
        var owner = User("reader", "user"); var admin = User("publisher", "admin");
        var document = new Document { OwnerId = owner.Id, RelativePath = "kept.txt", ContentHash = new string('a', 64) };
        AgentVersion? pinned = null;
        var sourceId = Guid.Empty;
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync(); db.Users.AddRange(owner, admin); db.Documents.Add(document);
            await db.SaveChangesAsync();
            if (agent)
            {
                sourceId = (await new KnowledgeSourceService(new EfKnowledgeSourceStore(db)).SaveAsync(admin.Id, null,
                    "lifecycle-source", "", true, [], [], "lifecycle-source", default)).Id;
                db.DocumentKnowledgeSources.Add(new() { DocumentId = document.Id, KnowledgeSourceId = sourceId });
                await db.SaveChangesAsync();
                pinned = await new AgentConfigurationService(new EfAgentConfigurationStore(db)).SaveAsync(admin.Id, null,
                    PostgresAgentConfigurationTests.Request([owner.Id, admin.Id], [], [sourceId]), "lifecycle-config", default);
            }
        }
        Task<Host> Start() => Host.StartAsync(failGeneration: false, configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext());
            services.AddScoped<IChatStore, EfChatStore>(); services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IAgentChatStore, EfAgentChatStore>();
        });
        var path = agent ? "/api/agent-chats" : "/api/chats";
        Guid id, untouched;
        await using (var host = await Start())
        {
            await Login(host, "reader");
            async Task<Guid> Create(string title)
            {
                var body = agent ? JsonSerializer.Serialize(new { agentId = pinned!.AgentId, title }) : JsonSerializer.Serialize(new { title });
                using var response = await host.SendAsync(HttpMethod.Post, path, body);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var created = json.RootElement.GetProperty("id").GetGuid();
                Assert.EndsWith($"{path}/{created}", response.Headers.Location!.ToString());
                return created;
            }
            id = await Create("first"); untouched = await Create("keep");
            using var rename = await host.SendAsync(HttpMethod.Patch, $"{path}/{id}", """{"title":"renamed"}""");
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
            var ids = new HashSet<Guid>();
            for (var offset = 0; offset < 2; offset++)
            {
                using var page = await host.SendAsync(HttpMethod.Get, $"{path}?limit=1&offset={offset}");
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                using var json = JsonDocument.Parse(await page.Content.ReadAsStringAsync());
                Assert.True(ids.Add(Assert.Single(json.RootElement.EnumerateArray()).GetProperty("id").GetGuid()));
                Assert.Equal(offset == 0 ? "true" : "false", page.Headers.GetValues("X-Has-More").Single());
            }
            Assert.True(ids.SetEquals([id, untouched]));
        }
        const long messageId = 9007199254740993;
        await using (var db = isolated.CreateContext())
        {
            db.ChatMessages.Add(new()
            {
                Id = messageId,
                ChatId = id,
                Content = "saved failure",
                Role = ChatMessageRole.Assistant,
                Status = ChatMessageStatus.Failed,
                Error = "safe error",
                Sources = ["kept.txt"],
                DocumentAccessTracked = true,
                DocumentReferences = [new() { MessageId = messageId, DocumentId = document.Id }]
            });
            await db.SaveChangesAsync();
            if (agent)
                await new AgentConfigurationService(new EfAgentConfigurationStore(db)).SaveAsync(admin.Id, pinned!.AgentId,
                    PostgresAgentConfigurationTests.Request([owner.Id, admin.Id], [], [sourceId]) with { Status = AgentStatus.Disabled }, "lifecycle-disable", default);
        }
        // The HTTP host and all request scopes are recreated; only PostgreSQL data survives.
        await using (var host = await Start())
        {
            await Login(host, "reader");
            using var detail = await host.SendAsync(HttpMethod.Get, $"{path}/{id}");
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            using var json = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
            Assert.Equal("renamed", json.RootElement.GetProperty("title").GetString());
            using var messages = await host.SendAsync(HttpMethod.Get, $"{path}/{id}/messages");
            Assert.Equal(HttpStatusCode.OK, messages.StatusCode);
            var message = Assert.Single((await messages.Content.ReadFromJsonAsync<ChatMessageResponse[]>())!);
            Assert.Equal(messageId, message.Id); Assert.Equal("saved failure", message.Content); Assert.Equal("failed", message.Status);
            using var archiveRename = await host.SendAsync(HttpMethod.Patch, $"{path}/{id}", """{"title":"archive"}""");
            Assert.Equal(HttpStatusCode.OK, archiveRename.StatusCode);
            await Login(host, "publisher");
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Patch, HttpMethod.Delete })
            {
                using var foreign = await host.SendAsync(method, $"{path}/{id}", method == HttpMethod.Patch ? """{"title":"foreign"}""" : null);
                Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            }
            await Login(host, "reader");
            using var deleted = await host.SendAsync(HttpMethod.Delete, $"{path}/{id}");
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            using var repeat = await host.SendAsync(HttpMethod.Delete, $"{path}/{id}");
            Assert.Equal(HttpStatusCode.NotFound, repeat.StatusCode);
            foreach (var suffix in new[] { "", "/messages" })
            {
                using var gone = await host.SendAsync(HttpMethod.Get, $"{path}/{id}{suffix}");
                Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
            }
        }
        await using var check = isolated.CreateContext();
        Assert.Equal(untouched, (await check.Chats.SingleAsync()).Id);
        Assert.Empty(await check.ChatMessages.ToArrayAsync()); Assert.Empty(await check.Set<MessageDocumentReference>().ToArrayAsync());
        Assert.Equal(document.Id, (await check.Documents.SingleAsync()).Id);
        if (agent)
        {
            Assert.Equal(pinned!.Id, (await check.Chats.SingleAsync()).AgentVersionId);
            Assert.Equal(2, await check.AgentVersions.CountAsync());
        }
    }

    private static async Task Login(Host host, string username)
    {
        using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username, password = "LIFECYCLE_TEST_PASSWORD" }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "LIFECYCLE_TEST_PASSWORD"); return user;
    }
}
