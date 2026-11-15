using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresAgentChatReadTests
{
    [PostgreSqlFact] public Task UserHistoryAndExport() => VerifyAsync("user");
    [PostgreSqlFact] public Task HeadHistoryAndExport() => VerifyAsync("department_head");
    [PostgreSqlFact] public Task KnowledgeAdminHistoryAndExport() => VerifyAsync("knowledge_admin");
    [PostgreSqlFact] public Task SystemAdminCannotReadForeignAgentChats() => VerifyAsync("admin");
    [PostgreSqlFact] public Task AuditorCannotReadOwnAgentChats() => VerifyAsync("auditor");

    private static async Task VerifyAsync(string role)
    {
        await using var isolated = await Database.CreateAsync();
        var actor = User("reader", role); var publisher = User("publisher", "admin");
        var firstGroup = new AppGroup { Name = "first" }; var secondGroup = new AppGroup { Name = "second" };
        var department = new Department { Name = "department" };
        var document = new Document { OwnerId = publisher.Id, RelativePath = "PRIVATE_FOLDER/report.txt", ContentHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("SOURCE_TEXT"))) };
        Guid sourceId;
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync();
            database.Users.AddRange(actor, publisher);
            database.Groups.AddRange(firstGroup, secondGroup);
            database.GroupMemberships.AddRange(new() { UserId = actor.Id, GroupId = firstGroup.Id }, new() { UserId = actor.Id, GroupId = secondGroup.Id });
            database.Departments.Add(department);
            database.UserDepartments.Add(new() { UserId = actor.Id, DepartmentId = department.Id });
            database.Documents.Add(document);
            database.DocumentUserAccess.Add(new() { DocumentId = document.Id, UserId = actor.Id });
            database.DepartmentSharedDocuments.Add(new() { DocumentId = document.Id });
            await database.SaveChangesAsync();
            var source = await new KnowledgeSourceService(new EfKnowledgeSourceStore(database)).SaveAsync(publisher.Id, null, "history-source", "", true, [], [], "seed-history-source", default);
            sourceId = source.Id;
            database.DocumentKnowledgeSources.Add(new() { DocumentId = document.Id, KnowledgeSourceId = sourceId });
            database.DepartmentSharedSources.Add(new() { KnowledgeSourceId = sourceId });
            await database.SaveChangesAsync();
        }
        async Task<AgentVersion> Save(Guid? id, bool assigned, AgentStatus status = AgentStatus.Active)
        {
            await using var database = isolated.CreateContext();
            return await new AgentConfigurationService(new EfAgentConfigurationStore(database)).SaveAsync(publisher.Id, id,
                PostgresAgentConfigurationTests.Request([publisher.Id], assigned ? [firstGroup.Id, secondGroup.Id] : [], [sourceId]) with { Status = status }, "agent-history", default);
        }
        var version = await Save(null, true); var hiddenVersion = await Save(null, false);
        var now = DateTime.UtcNow;
        Chat Bound(Guid owner, AgentVersion binding, string title, int order) => new() { UserId = owner, AgentId = binding.AgentId, AgentVersionId = binding.Id, Title = title, CreatedAtUtc = now, UpdatedAtUtc = now.AddMinutes(order) };
        var first = Bound(actor.Id, version, "own first", 3);
        var second = Bound(actor.Id, version, "own second", 1);
        var foreign = Bound(publisher.Id, version, "FOREIGN_PRIVATE_TITLE", 2);
        var hidden = Bound(actor.Id, hiddenVersion, "UNASSIGNED_TITLE", 4);
        var ordinary = new Chat { UserId = actor.Id, Title = "ordinary", CreatedAtUtc = now, UpdatedAtUtc = now.AddMinutes(5) };
        const long earliest = 9007199254740993, last = 9007199254740995;
        await using (var database = isolated.CreateContext())
        {
            database.AgentDepartments.Add(new() { AgentId = version.AgentId, DepartmentId = department.Id });
            database.Chats.AddRange(first, second, foreign, hidden, ordinary);
            database.ChatMessages.AddRange(Message(earliest, first.Id, "own question", document.Id), Message(last, first.Id, "PROTECTED_ANSWER", document.Id, document.RelativePath),
                new ChatMessage { Id = earliest + 1, ChatId = foreign.Id, Content = "FOREIGN_PRIVATE_BODY", CreatedAtUtc = now, DocumentAccessTracked = true });
            await database.SaveChangesAsync();
        }
        await using var host = await TestHost.StartAsync(configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IChatStore, EfChatStore>();
            services.AddScoped<IAgentChatStore, EfAgentChatStore>();
            services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
            services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
            services.AddScoped<IDocumentLibrary, FileDocumentLibrary>();
        });
        var root = host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot;
        Directory.CreateDirectory(Path.Combine(root, "PRIVATE_FOLDER"));
        await File.WriteAllTextAsync(Path.Combine(root, document.RelativePath), "SOURCE_TEXT");
        using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"reader","password":"AGENT_HISTORY_TEST_PASSWORD"}""");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        if (role == "auditor")
        {
            await DeniedAsync(host, first.Id, 403);
            using var list = await host.SendAsync(HttpMethod.Get, "/api/agent-chats");
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
            return;
        }
        foreach (var id in new[] { foreign.Id, hidden.Id, ordinary.Id, Guid.NewGuid() }) await DeniedAsync(host, id, 404);
        foreach (var (chat, offset) in new[] { (first, 0), (second, 1) })
        {
            using var page = await host.SendAsync(HttpMethod.Get, $"/api/agent-chats?limit=1&offset={offset}");
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Equal(chat.Id, Assert.Single((await page.Content.ReadFromJsonAsync<AgentChatResponse[]>())!).Id);
            Assert.Equal(offset == 0 ? "true" : "false", page.Headers.GetValues("X-Has-More").Single());
        }
        using (var page = await host.SendAsync(HttpMethod.Get, $"/api/agent-chats/{first.Id}/messages?limit=1"))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var row = Assert.Single((await page.Content.ReadFromJsonAsync<ChatMessageResponse[]>())!);
            Assert.Equal(last, row.Id);
            Assert.Equal(document.Id, Assert.Single(row.DocumentLinks).DocumentId);
            Assert.Equal($"/api/documents/{document.Id}/download", row.DocumentLinks[0].DownloadUrl);
            var cursor = page.Headers.GetValues("X-Next-Cursor").Single();
            Assert.Equal(last.ToString(), cursor);
            using var previous = await host.SendAsync(HttpMethod.Get, $"/api/agent-chats/{first.Id}/messages?beforeMessageId={earliest + 1}");
            Assert.Equal(earliest, Assert.Single((await previous.Content.ReadFromJsonAsync<ChatMessageResponse[]>())!).Id);
        }
        using (var export = await host.SendAsync(HttpMethod.Get, $"/api/agent-chats/{first.Id}/export"))
        {
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
            var text = await export.Content.ReadAsStringAsync();
            Assert.Contains("PROTECTED_ANSWER", text); Assert.Contains(last.ToString(), text);
            Assert.Contains($"/api/documents/{document.Id}/download", text);
            foreach (var forbidden in new[] { "FOREIGN_PRIVATE", "PRIVATE_FOLDER", "FIRST_PRIVATE_INSTRUCTIONS", "configured-model" }) Assert.DoesNotContain(forbidden, text);
            Assert.True(export.Headers.CacheControl!.NoStore);
            Assert.Equal("attachment", export.Content.Headers.ContentDisposition!.DispositionType);
            Assert.Equal("text/plain", export.Content.Headers.ContentType!.MediaType);
        }
        await using (var limitsDb = isolated.CreateContext())
        {
            var bounded = new EfAgentChatStore(limitsDb);
            await Assert.ThrowsAsync<doc_reader.Application.Exceptions.ChatExportTooLargeException>(() => bounded.GetExportMessagesAsync(actor.Id, first.Id, 100, 1, default));
            await Assert.ThrowsAsync<doc_reader.Application.Exceptions.ChatExportTooLargeException>(() => bounded.GetExportMessagesAsync(actor.Id, first.Id, 1, 100_000, default));
        }
        using (var renamed = await host.SendAsync(HttpMethod.Patch, $"/api/agent-chats/{second.Id}", $$"""{"title":"  renamed   chat ","agentId":"{{hiddenVersion.AgentId}}","userId":"{{publisher.Id}}"}"""))
        {
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
            Assert.Equal("renamed chat", (await renamed.Content.ReadFromJsonAsync<AgentChatResponse>())!.Title);
        }
        foreach (var title in new[] { "", "   ", new string('a', 201) })
        {
            using var invalid = await host.SendAsync(HttpMethod.Patch, $"/api/agent-chats/{second.Id}", System.Text.Json.JsonSerializer.Serialize(new { title }));
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        await using (var database = isolated.CreateContext())
        {
            var unchanged = await database.Chats.AsNoTracking().SingleAsync(chat => chat.Id == second.Id);
            Assert.Equal(actor.Id, unchanged.UserId); Assert.Equal(version.Id, unchanged.AgentVersionId);
            database.ChatMessages.Add(new() { ChatId = second.Id, Content = "LEGACY_PRIVATE_TEXT", UsedDocuments = true, CreatedAtUtc = now });
            await database.SaveChangesAsync();
        }
        await DeniedContentAsync(host, second.Id);
        using (var deleted = await host.SendAsync(HttpMethod.Delete, $"/api/agent-chats/{second.Id}")) Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await DeniedAsync(host, second.Id, 404);
        await using (var database = isolated.CreateContext()) await database.DocumentUserAccess.Where(access => access.DocumentId == document.Id).ExecuteDeleteAsync();
        await DeniedContentAsync(host, first.Id);
        using (var metadata = await host.SendAsync(HttpMethod.Get, $"/api/agent-chats/{first.Id}")) Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
        await using (var database = isolated.CreateContext()) { database.DocumentUserAccess.Add(new() { DocumentId = document.Id, UserId = actor.Id }); await database.SaveChangesAsync(); }
        await Save(version.AgentId, true, AgentStatus.Disabled);
        using (var archive = await host.SendAsync(HttpMethod.Get, $"/api/agent-chats/{first.Id}/export")) Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        using (var create = await host.SendAsync(HttpMethod.Post, "/api/agent-chats", $$"""{"agentId":"{{version.AgentId}}"}""")) Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        await using (var database = isolated.CreateContext()) await database.GroupMemberships.Where(member => member.GroupId == firstGroup.Id).ExecuteDeleteAsync();
        using (var archive = await host.SendAsync(HttpMethod.Get, $"/api/agent-chats/{first.Id}")) Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        await using (var database = isolated.CreateContext()) await database.GroupMemberships.Where(member => member.GroupId == secondGroup.Id).ExecuteDeleteAsync();
        await DeniedAsync(host, first.Id, 404);
        using (var empty = await host.SendAsync(HttpMethod.Get, "/api/agent-chats")) Assert.Empty((await empty.Content.ReadFromJsonAsync<AgentChatResponse[]>())!);
        if (role == "department_head")
        {
            await using var database = isolated.CreateContext();
            database.GroupMemberships.Add(new() { UserId = actor.Id, GroupId = firstGroup.Id }); await database.SaveChangesAsync();
            await database.UserDepartments.Where(member => member.UserId == actor.Id).ExecuteDeleteAsync();
            await DeniedAsync(host, first.Id, 404);
        }
        await using (var database = isolated.CreateContext())
        {
            Assert.Equal("FOREIGN_PRIVATE_TITLE", (await database.Chats.SingleAsync(chat => chat.Id == foreign.Id)).Title);
            Assert.Equal(version.Id, (await database.Chats.SingleAsync(chat => chat.Id == first.Id)).AgentVersionId);
            Assert.False(await database.ChatMessages.AnyAsync(message => message.ChatId == second.Id));
        }
        Assert.Equal(0, host.Generator.Calls);
    }

    private static async Task DeniedAsync(TestHost host, Guid id, int status)
    {
        var path = $"/api/agent-chats/{id}";
        foreach (var suffix in new[] { "", "/messages", "/export" })
        { using var response = await host.SendAsync(HttpMethod.Get, path + suffix); await ErrorAsync(response, status); }
        using var rename = await host.SendAsync(HttpMethod.Patch, path, """{"title":"must not change"}"""); await ErrorAsync(rename, status);
        using var delete = await host.SendAsync(HttpMethod.Delete, path); await ErrorAsync(delete, status);
    }
    private static async Task DeniedContentAsync(TestHost host, Guid id)
    {
        foreach (var suffix in new[] { "/messages", "/export" })
        { using var response = await host.SendAsync(HttpMethod.Get, $"/api/agent-chats/{id}" + suffix); await ErrorAsync(response, 403); }
    }
    private static async Task ErrorAsync(HttpResponseMessage response, int status)
    {
        Assert.Equal(status, (int)response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        foreach (var forbidden in new[] { "FOREIGN_PRIVATE", "PROTECTED_ANSWER", "LEGACY_PRIVATE", "PRIVATE_FOLDER", "FIRST_PRIVATE_INSTRUCTIONS" }) Assert.DoesNotContain(forbidden, body);
        Assert.Equal(status == 403 ? "access_denied" : "not_found", (await response.Content.ReadFromJsonAsync<ApiErrorResponse>())!.Code);
        Assert.Null(response.Content.Headers.ContentDisposition);
    }
    private static ChatMessage Message(long id, Guid chat, string text, Guid document, params string[] sources) => new()
    {
        Id = id,
        ChatId = chat,
        Role = ChatMessageRole.Assistant,
        Content = text,
        Sources = sources,
        DocumentAccessTracked = true,
        CreatedAtUtc = DateTime.UtcNow,
        Status = ChatMessageStatus.Completed,
        DocumentReferences = [new() { MessageId = id, DocumentId = document }]
    };
    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "AGENT_HISTORY_TEST_PASSWORD"); return user;
    }
}
