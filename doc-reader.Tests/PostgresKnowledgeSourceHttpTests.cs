using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.KnowledgeSources;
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
public sealed class PostgresKnowledgeSourceHttpTests
{
    [PostgreSqlFact] public Task RealSourcesWithFixturesDisabled() => VerifyAsync(false);
    [PostgreSqlFact] public Task RealSourcesWithFixturesEnabled() => VerifyAsync(true);

    private static async Task VerifyAsync(bool enabled)
    {
        await using var isolated = await Database.CreateAsync();
        var users = new[] { User("admin"), User("knowledge_admin"), User("user"), User("department_head"), User("auditor") };
        var first = new AppGroup { Name = "first" }; var second = new AppGroup { Name = "second" };
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync(); database.Users.AddRange(users); database.Groups.AddRange(first, second);
            foreach (var user in users.Skip(1)) database.GroupMemberships.AddRange(new() { UserId = user.Id, GroupId = first.Id }, new() { UserId = user.Id, GroupId = second.Id });
            await database.SaveChangesAsync();
        }
        async Task<Host> Start(AppUser? user)
        {
            var host = await Host.StartAsync(configureServices: services =>
            {
                services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
                services.AddScoped<IKnowledgeSourceStore, EfKnowledgeSourceStore>(); services.AddSingleton(new ApiFixtureOptions(enabled));
            });
            if (user is not null)
            {
                using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = user.Username, password = "KNOWLEDGE_HTTP_TEST_PASSWORD" }));
                Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            }
            return host;
        }
        await using var admin = await Start(users[0]);
        await using var manager = await Start(users[1]);
        await using var anonymous = await Start(null);
        await Error(anonymous, HttpMethod.Get, "/api/admin/knowledge-sources", null, 401);
        var settings = new SaveKnowledgeSourceRequest(" Source ", "", true, new([users[0].Id], [first.Id, second.Id]));
        string Body(object value) => JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        async Task<KnowledgeSourceResponse> Create(SaveKnowledgeSourceRequest request)
        {
            using var response = await admin.SendAsync(HttpMethod.Post, "/api/admin/knowledge-sources", Body(request));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode); Assert.False(response.Headers.Contains("X-API-Implementation"));
            var row = (await response.Content.ReadFromJsonAsync<KnowledgeSourceResponse>())!;
            Assert.Equal($"/api/admin/knowledge-sources/{row.Id}", response.Headers.Location!.AbsolutePath);
            Assert.Equal(request.Access.UserIds.Order(), row.Access.UserIds.Order());
            Assert.Equal(request.Access.GroupIds.Order(), row.Access.GroupIds.Order());
            return row;
        }
        var source = await Create(settings); var other = await Create(settings with { Name = "Other" });
        var hidden = await Create(settings with { Name = "PRIVATE_UNASSIGNED_SOURCE", Access = new([], []) });
        var path = $"/api/admin/knowledge-sources/{source.Id}";
        foreach (var host in new[] { admin, manager })
        {
            var ordered = new[] { source.Id, other.Id }.Order().ToArray();
            for (var offset = 0; offset < 2; offset++)
            {
                using var page = await host.SendAsync(HttpMethod.Get, $"/api/admin/knowledge-sources?limit=1&offset={offset}");
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                Assert.Equal(ordered[offset], Assert.Single((await page.Content.ReadFromJsonAsync<KnowledgeSourceResponse[]>())!).Id);
                Assert.Equal(offset == 0 ? "true" : "false", page.Headers.GetValues("X-Has-More").Single());
            }
            foreach (var id in new[] { hidden.Id, Guid.NewGuid(), first.Id })
            {
                await Error(host, HttpMethod.Get, $"/api/admin/knowledge-sources/{id}", null, 404);
                await Error(host, HttpMethod.Put, $"/api/admin/knowledge-sources/{id}", Body(new UpdateKnowledgeSourceRequest("test", "", true)), 404);
            }
        }
        await Error(admin, HttpMethod.Delete, $"/api/admin/knowledge-sources/{hidden.Id}", null, 404);
        using (var update = await manager.SendAsync(HttpMethod.Put, path, Body(new
        {
            name = " updated ",
            description = "",
            isEnabled = false,
            actorId = users[0].Id,
            access = new { userIds = new[] { users[1].Id }, groupIds = Array.Empty<Guid>() }
        })))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            var row = (await update.Content.ReadFromJsonAsync<KnowledgeSourceResponse>())!;
            Assert.Equal("updated", row.Name); Assert.False(row.IsEnabled);
            Assert.Equal(new[] { users[0].Id }, row.Access.UserIds); Assert.Equal(2, row.Access.GroupIds.Count);
        }
        await using (var database = isolated.CreateContext())
        {
            var row = await database.KnowledgeSources.AsNoTracking().SingleAsync(row => row.Id == source.Id);
            Assert.Equal(users[1].Id, row.UpdatedByUserId);
            Assert.False(await database.KnowledgeSourceUserAccess.AnyAsync(access => access.KnowledgeSourceId == source.Id && access.UserId == users[1].Id));
        }
        await Error(manager, HttpMethod.Post, "/api/admin/knowledge-sources", Body(settings), 403);
        await Error(manager, HttpMethod.Delete, path, null, 403);
        await Error(manager, HttpMethod.Put, path + "/access", Body(new SetResourceAccessRequest(new([users[1].Id], []))), 403);
        foreach (var user in users.Skip(2))
        {
            await using var host = await Start(user);
            foreach (var command in new[] { (HttpMethod.Get, "/api/admin/knowledge-sources", (string?)null), (HttpMethod.Get, path, null),
                (HttpMethod.Post, "/api/admin/knowledge-sources", Body(settings)), (HttpMethod.Put, path, Body(new UpdateKnowledgeSourceRequest("test", "", true))), (HttpMethod.Delete, path, null) })
                await Error(host, command.Item1, command.Item2, command.Item3, 403);
        }
        using (var csrf = await admin.SendAsync(HttpMethod.Put, path, Body(new UpdateKnowledgeSourceRequest("test", "", true)), csrf: false)) Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        foreach (var body in new[] { "{}", Body(settings with { Name = " " }), Body(settings with { Access = null! }) })
            await Error(admin, HttpMethod.Post, "/api/admin/knowledge-sources", body, 400);
        await Error(admin, HttpMethod.Post, "/api/admin/knowledge-sources", Body(settings with { Access = new([Guid.NewGuid()], []) }), 409);
        await using (var database = isolated.CreateContext()) Assert.Equal(3, await database.KnowledgeSources.CountAsync());

        // Domain writes and audit are one transaction.
        await using (var database = isolated.CreateContext()) await database.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events ADD CONSTRAINT deny_source_audit CHECK (\"Action\" NOT IN ('knowledge_source.updated','knowledge_source.deleted')) NOT VALID");
        await Error(manager, HttpMethod.Put, path, Body(new UpdateKnowledgeSourceRequest("must roll back", "", true)), 500);
        await Error(admin, HttpMethod.Delete, $"/api/admin/knowledge-sources/{other.Id}", null, 500);
        await using (var database = isolated.CreateContext())
        {
            Assert.Equal("updated", (await database.KnowledgeSources.SingleAsync(row => row.Id == source.Id)).Name);
            Assert.True(await database.KnowledgeSources.AnyAsync(row => row.Id == other.Id));
            Assert.Equal(2, await database.KnowledgeSourceGroupAccess.CountAsync(access => access.KnowledgeSourceId == other.Id));
            await database.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events DROP CONSTRAINT deny_source_audit");
        }
        using (var deleted = await admin.SendAsync(HttpMethod.Delete, $"/api/admin/knowledge-sources/{other.Id}")) Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await Error(admin, HttpMethod.Delete, $"/api/admin/knowledge-sources/{other.Id}", null, 404);
        await using (var database = isolated.CreateContext())
        {
            database.Documents.Add(new() { OwnerId = users[0].Id, RelativePath = "registered.txt", ContentHash = new string('a', 64), KnowledgeSources = [new() { KnowledgeSourceId = source.Id }] });
            await database.SaveChangesAsync();
        }
        await Error(admin, HttpMethod.Delete, path, null, 409);
        var referenced = await Create(settings with { Name = "version referenced" });
        await using (var database = isolated.CreateContext())
            await new AgentConfigurationService(new EfAgentConfigurationStore(database)).SaveAsync(users[0].Id, null, PostgresAgentConfigurationTests.Request([], [], [referenced.Id]), "source-version-reference", default);
        await Error(admin, HttpMethod.Delete, $"/api/admin/knowledge-sources/{referenced.Id}", null, 409);
        var jobSource = await Create(settings with { Name = "job referenced" });
        await using (var database = isolated.CreateContext())
        {
            var document = await database.Documents.SingleAsync();
            database.ProcessingJobs.Add(new()
            {
                DocumentId = document.Id,
                KnowledgeSourceId = jobSource.Id,
                RequestedByUserId = users[0].Id,
                ContentHash = document.ContentHash,
                ExtractionKey = new string('b', 64),
                DocumentAccessVersion = document.AccessVersion
            });
            await database.SaveChangesAsync();
        }
        await Error(admin, HttpMethod.Delete, $"/api/admin/knowledge-sources/{jobSource.Id}", null, 409);

        await using (var database = isolated.CreateContext()) await database.GroupMemberships.Where(member => member.UserId == users[1].Id && member.GroupId == first.Id).ExecuteDeleteAsync();
        using (var retained = await manager.SendAsync(HttpMethod.Get, path)) Assert.Equal(HttpStatusCode.OK, retained.StatusCode);
        await using (var database = isolated.CreateContext()) await database.GroupMemberships.Where(member => member.UserId == users[1].Id && member.GroupId == second.Id).ExecuteDeleteAsync();
        await Error(manager, HttpMethod.Get, path, null, 404);
        await Error(manager, HttpMethod.Put, path, Body(new UpdateKnowledgeSourceRequest("revoked", "", true)), 404);
        using (var empty = await manager.SendAsync(HttpMethod.Get, "/api/admin/knowledge-sources")) Assert.Empty((await empty.Content.ReadFromJsonAsync<KnowledgeSourceResponse[]>())!);
        await using (var database = isolated.CreateContext()) { database.GroupMemberships.Add(new() { UserId = users[1].Id, GroupId = first.Id }); await database.SaveChangesAsync(); }
        using (var revoke = await admin.SendAsync(HttpMethod.Put, path + "/access", Body(new SetResourceAccessRequest(new([users[0].Id], []))))) Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        await Error(manager, HttpMethod.Get, path, null, 404);
        await using (var database = isolated.CreateContext()) Assert.True(await database.AuditEvents.AnyAsync(entry => entry.Action == "knowledge_source.deleted" && entry.EntityId == other.Id.ToString()));
        Assert.Equal(0, admin.Generator.Calls); Assert.Equal(0, manager.Generator.Calls);
    }
    private static async Task Error(Host host, HttpMethod method, string path, string? body, int status)
    {
        using var response = await host.SendAsync(method, path, body);
        Assert.Equal(status, (int)response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("PRIVATE_UNASSIGNED_SOURCE", text); Assert.DoesNotContain("KNOWLEDGE_HTTP_TEST_PASSWORD", text);
        using var json = JsonDocument.Parse(text);
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), json.RootElement.GetProperty("requestId").GetString());
    }
    private static AppUser User(string role)
    {
        var user = new AppUser { Username = role, NormalizedUsername = role.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "KNOWLEDGE_HTTP_TEST_PASSWORD"); return user;
    }
}
