using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresMessageRequestTests
{
    private const string Previous = "20261029094345_DepartmentsAndResourceBoundaries";
    private const string Body = """{"prompt":"question","useDocuments":true}""";
    [PostgreSqlFact] public Task OrdinaryReplaySurvivesRestartButNeverRevocationOrDeletion() => VerifyAsync(false);
    [PostgreSqlFact] public Task AgentReplaySurvivesRestartButNeverRevocationOrDeletion() => VerifyAsync(true);

    private static async Task VerifyAsync(bool agent)
    {
        await using var isolated = await Database.CreateAsync();
        var reader = User("reader", "user"); var admin = User("publisher", "admin");
        const string contents = "source text";
        var document = new Document { OwnerId = admin.Id, RelativePath = "source.txt", ContentHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(contents))) };
        var legacy = new Chat { UserId = reader.Id, Title = "keep legacy", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        var chat = new Chat { UserId = reader.Id, Title = "keyed", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using (var db = isolated.CreateContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(Previous);
            db.Users.AddRange(reader, admin); db.Chats.Add(legacy);
            document.Users.Add(new() { DocumentId = document.Id, UserId = reader.Id });
            var legacyMessage = new ChatMessage
            {
                Id = 9007199254740993,
                ChatId = legacy.Id,
                Role = ChatMessageRole.Assistant,
                Status = ChatMessageStatus.Completed,
                DocumentAccessTracked = true,
                Content = "legacy content",
                CreatedAtUtc = DateTime.UtcNow
            };
            await db.SaveChangesAsync();
            await LegacyDocuments.InsertAsync(db, document);
            await LegacyChatMessages.InsertAsync(db, [legacyMessage]);
            if (agent)
            {
                var source = await new KnowledgeSourceService(new EfKnowledgeSourceStore(db)).SaveAsync(admin.Id, null, "key-source", "", true, [], [], "key-source", default);
                db.DocumentKnowledgeSources.Add(new() { DocumentId = document.Id, KnowledgeSourceId = source.Id }); await db.SaveChangesAsync();
                var version = await new AgentConfigurationService(new EfAgentConfigurationStore(db)).SaveAsync(admin.Id, null,
                    PostgresAgentConfigurationTests.Request([reader.Id, admin.Id], [], [source.Id]), "key-config", default);
                chat.AgentId = version.AgentId; chat.AgentVersionId = version.Id;
            }
            db.Chats.Add(chat); await db.SaveChangesAsync();
            await db.Database.MigrateAsync(); await db.Database.MigrateAsync();
            Assert.Empty(await db.Set<ChatMessageRequest>().ToArrayAsync());
        }
        var script = new MessageRequestHttpTests.Script();
        async Task<Host> Start()
        {
            var host = await Host.StartAsync(configureServices: services =>
            {
                services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
                services.AddScoped<IChatStore, EfChatStore>(); services.AddScoped<IAgentChatStore, EfAgentChatStore>(); services.AddScoped<IAgentMessageStore, EfAgentMessageStore>();
                services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>(); services.AddScoped<IDocumentLibrary, FileDocumentLibrary>();
                services.AddSingleton<IAnswerGenerator>(script); services.AddSingleton<IAgentAnswerGenerator>(script);
            });
            await File.WriteAllTextAsync(Path.Combine(host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot, document.RelativePath), contents);
            await Login(host, "reader"); return host;
        }
        var path = $"/api/{(agent ? "agent-chats" : "chats")}/{chat.Id}/messages";
        var key = Guid.NewGuid(); long messageId;
        await using (var host = await Start())
        {
            MessageRequestHttpTests.Key(host, key);
            using var response = await host.SendAsync(HttpMethod.Post, path, Body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var message = (await response.Content.ReadFromJsonAsync<ChatMessageResponse>())!; messageId = message.Id;
            Assert.Equal(document.Id, Assert.Single(message.DocumentLinks).DocumentId);
        }
        Assert.Equal(1, script.Calls);
        // Model and message were persisted, but request finalization was lost before
        // restart. Keep the durable message link as it was before finalization.
        await using (var database = isolated.CreateContext())
        {
            var changed = await database.Set<ChatMessageRequest>().Where(request => request.ChatId == chat.Id && request.Key == key)
                .ExecuteUpdateAsync(update => update.SetProperty(request => request.Status, MessageRequestStatus.Pending));
            Assert.Equal(1, changed);
        }
        // Recreate the HTTP host; no request cache survives outside PostgreSQL.
        await using (var host = await Start())
        {
            MessageRequestHttpTests.Key(host, key);
            using var replay = await host.SendAsync(HttpMethod.Post, path, Body);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(messageId, (await replay.Content.ReadFromJsonAsync<ChatMessageResponse>())!.Id);
            using var conflict = await host.SendAsync(HttpMethod.Post, path, """{"prompt":"different","useDocuments":true}""");
            await MessageRequestHttpTests.Error(conflict, 409, "idempotency_conflict");
            await using (var db = isolated.CreateContext()) await db.DocumentUserAccess.Where(access => access.DocumentId == document.Id).ExecuteDeleteAsync();
            using var revoked = await host.SendAsync(HttpMethod.Post, path, Body);
            Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
            Assert.DoesNotContain("saved answer", await revoked.Content.ReadAsStringAsync());
            await using (var db = isolated.CreateContext()) { db.DocumentUserAccess.Add(new() { DocumentId = document.Id, UserId = reader.Id }); await db.SaveChangesAsync(); }
            await Login(host, "publisher");
            using var foreign = await host.SendAsync(HttpMethod.Post, path, Body);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            await Login(host, "reader");
            if (agent)
            {
                await using var db = isolated.CreateContext();
                await db.AgentVersions.Where(version => version.Id == chat.AgentVersionId).ExecuteUpdateAsync(update => update.SetProperty(version => version.Status, AgentState.Disabled));
                using var archive = await host.SendAsync(HttpMethod.Post, path, Body);
                Assert.Equal(HttpStatusCode.OK, archive.StatusCode); // Replay is a protected archival read, not a new inference.
                MessageRequestHttpTests.Key(host, Guid.NewGuid());
                using var inactive = await host.SendAsync(HttpMethod.Post, path, Body);
                await MessageRequestHttpTests.Error(inactive, 404, "not_found");
                using var inactiveRepeat = await host.SendAsync(HttpMethod.Post, path, Body);
                await MessageRequestHttpTests.Error(inactiveRepeat, 404, "not_found");
                Assert.Equal(1, script.Calls);
            }
            var pending = Guid.NewGuid();
            await using (var db = isolated.CreateContext())
            {
                var original = await db.Set<ChatMessageRequest>().SingleAsync(request => request.Key == key);
                var store = new EfMessageRequestStore(db);
                Assert.True((await store.BeginAsync(reader.Id, chat.Id, pending, original.BodyHash, agent, default))!.IsNew);
                var down = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(Previous));
                Assert.Equal(PostgresErrorCodes.CheckViolation, down.SqlState);
                // Empty newer migrations can already be rolled back before an older data guard stops the chain.
                // Restore the current schema before exercising the current application model again.
                await db.Database.MigrateAsync();
            }
            MessageRequestHttpTests.Key(host, pending);
            using var interrupted = await host.SendAsync(HttpMethod.Post, path, Body);
            await MessageRequestHttpTests.Error(interrupted, 409, "message_request_in_progress");
            MessageRequestHttpTests.Key(host, key);
            await using (var db = isolated.CreateContext()) await db.ChatMessages.Where(message => message.Id == messageId).ExecuteDeleteAsync();
            using var missingResult = await host.SendAsync(HttpMethod.Post, path, Body);
            await MessageRequestHttpTests.Error(missingResult, 409, "message_result_unavailable");
            Assert.Equal(1, script.Calls);
            var chatPath = $"/api/{(agent ? "agent-chats" : "chats")}/{chat.Id}";
            using var deleted = await host.SendAsync(HttpMethod.Delete, chatPath); Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            using var gone = await host.SendAsync(HttpMethod.Post, path, Body); Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }
        await using var check = isolated.CreateContext();
        Assert.Empty(await check.Set<ChatMessageRequest>().ToArrayAsync());
        Assert.Equal(legacy.Id, (await check.Chats.SingleAsync()).Id);
        Assert.Equal(9007199254740993, (await check.ChatMessages.SingleAsync()).Id);
        Assert.Equal("legacy content", (await check.ChatMessages.SingleAsync()).Content);
        Assert.Equal(document.Id, (await check.Documents.SingleAsync()).Id);
    }

    [PostgreSqlFact]
    public async Task ConcurrentIndependentConnectionsReserveOneKeyAndConstraintsRejectInvalidRows()
    {
        await using var isolated = await Database.CreateAsync();
        var user = User("reader", "user"); var chat = new Chat { UserId = user.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using (var db = isolated.CreateContext()) { await db.Database.MigrateAsync(); db.Users.Add(user); db.Chats.Add(chat); await db.SaveChangesAsync(); }
        var key = Guid.NewGuid(); var hash = new string('a', 64);
        async Task<bool> Reserve()
        {
            await using var db = isolated.CreateContext();
            return (await new EfMessageRequestStore(db).BeginAsync(user.Id, chat.Id, key, hash, false, default))!.IsNew;
        }
        var results = await Task.WhenAll(Reserve(), Reserve()); Assert.Single(results, created => created);
        await using (var db = isolated.CreateContext())
        {
            Assert.Single(await db.Set<ChatMessageRequest>().ToArrayAsync());
            Assert.Null(await new EfMessageRequestStore(db).BeginAsync(Guid.NewGuid(), chat.Id, key, hash, false, default));
        }
        await isolated.AssertDatabaseErrorAsync(db =>
        { db.Set<ChatMessageRequest>().Add(new() { ChatId = chat.Id, Key = Guid.Empty, BodyHash = hash, CreatedAtUtc = DateTime.UtcNow }); return db.SaveChangesAsync(); }, PostgresErrorCodes.CheckViolation);
        await isolated.AssertDatabaseErrorAsync(db =>
        { db.Set<ChatMessageRequest>().Add(new() { ChatId = chat.Id, Key = Guid.NewGuid(), BodyHash = "invalid", CreatedAtUtc = DateTime.UtcNow }); return db.SaveChangesAsync(); }, PostgresErrorCodes.CheckViolation);
    }

    private static async Task Login(Host host, string name)
    {
        using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = name, password = "REQUEST_TEST_PASSWORD" }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "REQUEST_TEST_PASSWORD"); return user;
    }
}
