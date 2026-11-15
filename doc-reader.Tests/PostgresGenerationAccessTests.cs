using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Errors;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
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
public sealed class PostgresGenerationAccessTests
{
    [PostgreSqlFact] public Task UserGeneration() => VerifyAsync("user");
    [PostgreSqlFact] public Task HeadGeneration() => VerifyAsync("department_head");
    [PostgreSqlFact] public Task KnowledgeAdminGeneration() => VerifyAsync("knowledge_admin");
    [PostgreSqlFact] public Task SystemAdminGeneration() => VerifyAsync("admin");
    [PostgreSqlFact] public Task AuditorCannotGenerate() => VerifyAsync("auditor");

    private static async Task VerifyAsync(string role)
    {
        var port = int.Parse(Environment.GetEnvironmentVariable("GEO_AI_TEST_QDRANT_GRPC_PORT")!);
        await using var isolated = await Database.CreateAsync();
        var actor = User("reader", role); var owner = User("owner", "admin");
        var group = new AppGroup { Name = "readers" }; var department = new Department { Name = "assigned" };
        const string contents = "ALLOWED_DOCUMENT_TEXT";
        var document = new Document { OwnerId = owner.Id, RelativePath = "allowed.txt", ContentHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(contents))) };
        var hidden = new Document { OwnerId = owner.Id, RelativePath = "hidden.txt", ContentHash = new string('a', 64) };
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync();
            database.Users.AddRange(actor, owner);
            database.Groups.Add(group); database.Departments.Add(department);
            database.GroupMemberships.Add(new() { UserId = actor.Id, GroupId = group.Id });
            database.UserDepartments.Add(new() { UserId = actor.Id, DepartmentId = department.Id });
            database.Documents.AddRange(document, hidden);
            database.DocumentGroupAccess.Add(new() { DocumentId = document.Id, GroupId = group.Id });
            database.DocumentDepartments.Add(new() { DocumentId = document.Id, DepartmentId = department.Id });
            await database.SaveChangesAsync();
        }
        using var model = new GenerationAccessTests.SyntheticModel();
        var collection = "generation-access-" + Guid.NewGuid().ToString("N");
        await using var host = await TestHost.StartAsync(configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IChatStore, EfChatStore>();
            services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
            services.AddScoped<IDocumentLibrary, FileDocumentLibrary>();
            services.AddSingleton<IAnswerGenerator>(provider => new RagPipeline(TestInferenceLimits.WithIndexing(provider.GetRequiredService<BackendOptions>() with
            {
                Vector = new(collection, 4),
                Endpoints = provider.GetRequiredService<BackendOptions>().Endpoints with { QdrantHost = "127.0.0.1", QdrantGrpcPort = port }
            }), model, provider.GetRequiredService<IDocumentScopeValidator>()));
        });
        await File.WriteAllTextAsync(Path.Combine(host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot, "allowed.txt"), contents);
        // The unassigned file does not exist: reading it would fail the positive request.
        async Task Login()
        {
            using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"reader","password":"GENERATION_TEST_PASSWORD"}""");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        async Task<Guid> CreateChat()
        {
            using var response = await host.SendAsync(HttpMethod.Post, "/api/chats", """{"title":"generation test"}""");
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<ChatSummaryResponse>())!.Id;
        }
        await Login();
        if (role == "auditor")
        {
            foreach (var useDocuments in new[] { false, true })
            {
                using var response = await host.SendAsync(HttpMethod.Post, "/query", useDocuments ? """{"prompt":"test","useDocuments":true}""" : """{"prompt":"test","useDocuments":false}""");
                await Denied(response);
            }
            Assert.Equal(0, model.GenerationCalls); Assert.Equal(0, model.EmbedCalls);
            return;
        }
        // Registered documents must be indexed before the positive RAG scenario.
        await using (var database = isolated.CreateContext())
        {
            var catalog = new EfDocumentCatalogStore(database);
            var row = Assert.Single(await catalog.ReadableAsync(actor.Id, default), item => item.Id == document.Id);
            var source = await SourceDocumentReader.ReadAsync(row, actor.Id, catalog,
                new DocumentContentReader(host.Services.GetRequiredService<BackendOptions>(), settings: TestDocumentLimits.Settings), default);
            Assert.NotNull(source);
            var pipeline = Assert.IsType<RagPipeline>(host.Services.GetRequiredService<IAnswerGenerator>());
            await pipeline.IndexAsync(source, token => catalog.ValidateAsync(actor.Id, [source], token), default);
        }
        using (var plain = await host.SendAsync(HttpMethod.Post, "/query", """{"prompt":"plain question","useDocuments":false}""")) Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        var chatId = await CreateChat();
        using (var success = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chatId}/messages", """{"prompt":"document question","useDocuments":true}"""))
        {
            Assert.Equal(HttpStatusCode.OK, success.StatusCode);
            Assert.Equal(document.Id, Assert.Single((await success.Content.ReadFromJsonAsync<ChatMessageResponse>())!.DocumentLinks).DocumentId);
        }
        Assert.Contains(contents, model.Prompts.Last());
        Assert.DoesNotContain("hidden.txt", string.Join("\n", model.Prompts));

        // The cached index means this embed is the question embedding, immediately before search.
        var calls = model.GenerationCalls;
        model.OnEmbed = async () =>
        {
            await using var database = isolated.CreateContext();
            await database.GroupMemberships.Where(member => member.UserId == actor.Id).ExecuteDeleteAsync();
        };
        using (var denied = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chatId}/messages", """{"prompt":"revocation before search","useDocuments":true}""")) await Denied(denied);
        Assert.Equal(calls, model.GenerationCalls);
        await AssertFailed(isolated, chatId);
        model.OnEmbed = null;
        using (var continuation = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chatId}/messages", """{"prompt":"new unprotected question","useDocuments":false}"""))
            Assert.Equal(HttpStatusCode.OK, continuation.StatusCode);
        Assert.DoesNotContain("MODEL_PRIVATE_RESPONSE", model.Prompts.Last());
        Assert.DoesNotContain(contents, model.Prompts.Last());

        foreach (var change in new[] { "history", "scope", "role", "logout", "expiry", "deleted-chat", "query-role", "query-logout", "query-expiry" })
        {
            await using (var database = isolated.CreateContext())
            {
                await database.Users.Where(user => user.Id == actor.Id).ExecuteUpdateAsync(update => update.SetProperty(user => user.Role, role));
                await database.Documents.Where(row => row.Id == document.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.IsEnabled, true));
                if (!await database.GroupMemberships.AnyAsync(member => member.UserId == actor.Id)) database.GroupMemberships.Add(new() { UserId = actor.Id, GroupId = group.Id });
                if (!await database.UserDepartments.AnyAsync(member => member.UserId == actor.Id)) database.UserDepartments.Add(new() { UserId = actor.Id, DepartmentId = department.Id });
                await database.SaveChangesAsync();
            }
            await Login();
            var target = await CreateChat();
            if (change is "history" or "scope")
            {
                await using var database = isolated.CreateContext();
                database.ChatMessages.Add(new()
                {
                    ChatId = target,
                    Content = "HISTORY_PRIVATE_QUESTION",
                    Role = ChatMessageRole.User,
                    CreatedAtUtc = DateTime.UtcNow,
                    DocumentAccessTracked = true,
                    Status = ChatMessageStatus.Completed,
                    DocumentReferences = [new() { DocumentId = document.Id }]
                });
                database.ChatMessages.Add(new()
                {
                    ChatId = target,
                    Content = "HISTORY_PRIVATE_BODY",
                    Role = ChatMessageRole.Assistant,
                    CreatedAtUtc = DateTime.UtcNow,
                    DocumentAccessTracked = true,
                    Status = ChatMessageStatus.Completed,
                    DocumentReferences = [new() { DocumentId = document.Id }]
                });
                await database.SaveChangesAsync();
            }
            model.OnGenerate = async () =>
            {
                await using var database = isolated.CreateContext();
                switch (change.Replace("query-", ""))
                {
                    case "history": await database.GroupMemberships.Where(member => member.UserId == actor.Id).ExecuteDeleteAsync(); break;
                    case "scope" when role == "department_head": await database.UserDepartments.Where(member => member.UserId == actor.Id).ExecuteDeleteAsync(); break;
                    case "scope": await database.Documents.Where(row => row.Id == document.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.IsEnabled, false)); break;
                    case "role": await database.Users.Where(user => user.Id == actor.Id).ExecuteUpdateAsync(update => update.SetProperty(user => user.Role, "auditor")); break;
                    case "logout": await database.AuthSessions.Where(session => session.UserId == actor.Id).ExecuteDeleteAsync(); break;
                    case "expiry": await database.AuthSessions.Where(session => session.UserId == actor.Id).ExecuteUpdateAsync(update => update.SetProperty(session => session.ExpiresAtUtc, DateTime.UtcNow.AddSeconds(-1))); break;
                    case "deleted-chat": await database.Chats.Where(chat => chat.Id == target).ExecuteDeleteAsync(); break;
                }
            };
            var query = change.StartsWith("query-", StringComparison.Ordinal);
            using (var response = await host.SendAsync(HttpMethod.Post, query ? "/query" : $"/api/chats/{target}/messages", """{"prompt":"controlled revocation","useDocuments":false}""")) await Denied(response);
            if (change != "deleted-chat" && !query) await AssertFailed(isolated, target);
            if (query)
            {
                await using var database = isolated.CreateContext();
                Assert.False(await database.ChatMessages.AnyAsync(message => message.ChatId == target));
            }
            model.OnGenerate = null;
        }
    }

    private static async Task AssertFailed(Database isolated, Guid chatId)
    {
        await using var database = isolated.CreateContext();
        var message = await database.ChatMessages.Where(message => message.ChatId == chatId && message.Role == ChatMessageRole.Assistant).OrderByDescending(message => message.Id).FirstAsync();
        Assert.Equal(ChatMessageStatus.Failed, message.Status);
        Assert.Empty(message.Content); Assert.Empty(message.Sources);
        Assert.Equal(0, message.DocumentsSearched);
    }
    private static async Task Denied(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("MODEL_PRIVATE_RESPONSE", text); Assert.DoesNotContain("HISTORY_PRIVATE_BODY", text);
        var error = (await response.Content.ReadFromJsonAsync<ApiErrorResponse>())!;
        Assert.Equal("access_denied", error.Code);
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), error.RequestId);
    }
    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "GENERATION_TEST_PASSWORD"); return user;
    }
}
