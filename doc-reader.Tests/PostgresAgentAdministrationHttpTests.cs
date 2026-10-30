using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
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
public sealed class PostgresAgentAdministrationHttpTests
{
    [PostgreSqlFact] public Task RealCrudIgnoresDisabledFixtureMode() => VerifyAsync(false);
    [PostgreSqlFact] public Task RealCrudIgnoresEnabledFixtureMode() => VerifyAsync(true);

    private static async Task VerifyAsync(bool fixtures)
    {
        await using var isolated = await Database.CreateAsync();
        var users = new[] { User("admin"), User("user"), User("department_head"), User("knowledge_admin"), User("auditor") };
        Guid sourceId;
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync(); database.Users.AddRange(users); await database.SaveChangesAsync();
            var source = await new doc_reader.Application.Services.KnowledgeSourceService(new EfKnowledgeSourceStore(database))
                .SaveAsync(users[0].Id, null, "source", "", true, [], [], "seed-source", default);
            sourceId = source.Id;
        }
        async Task<Host> Start(AppUser user)
        {
            var host = await Host.StartAsync(configureServices: services =>
            {
                services.AddScoped(_ => isolated.CreateContext());
                services.AddScoped<IAccountStore, EfAccountStore>();
                services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
                services.AddScoped<IAgentChatStore, EfAgentChatStore>();
                services.AddScoped<IChatStore, EfChatStore>();
                services.AddSingleton(new ApiFixtureOptions(fixtures));
            });
            using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = user.Username, password = "AGENT_ADMIN_TEST_PASSWORD" }));
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            return host;
        }
        await using var admin = await Start(users[0]);
        var request = PostgresAgentConfigurationTests.Request([users[1].Id], [], [sourceId]);
        var body = JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var missingStatus = JsonNode.Parse(body)!;
        missingStatus.AsObject().Remove("status");
        await Error(admin, HttpMethod.Post, "/api/admin/agents", missingStatus.ToJsonString(), 400);
        using var created = await admin.SendAsync(HttpMethod.Post, "/api/admin/agents", body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.False(created.Headers.Contains("X-API-Implementation"));
        var first = (await created.Content.ReadFromJsonAsync<AgentConfigurationResponse>())!;
        var path = $"/api/admin/agents/{first.Id}";
        Assert.Equal(path, created.Headers.Location!.AbsolutePath);
        Assert.Equal("1", first.InstructionsVersion); Assert.Equal(users[0].Id, first.UpdatedByUserId);
        using (var get = await admin.SendAsync(HttpMethod.Get, path)) Assert.Equal(first.Id, (await get.Content.ReadFromJsonAsync<AgentConfigurationResponse>())!.Id);
        using (var update = await admin.SendAsync(HttpMethod.Put, path, JsonSerializer.Serialize(request with { Name = "updated", SystemInstructions = "PRIVATE_UPDATED_INSTRUCTIONS" }, new JsonSerializerOptions(JsonSerializerDefaults.Web))))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            Assert.Equal("2", (await update.Content.ReadFromJsonAsync<AgentConfigurationResponse>())!.InstructionsVersion);
        }
        using var versions = await admin.SendAsync(HttpMethod.Get, path + "/versions?limit=1");
        Assert.Equal(HttpStatusCode.OK, versions.StatusCode);
        var latest = Assert.Single((await versions.Content.ReadFromJsonAsync<AgentVersionResponse[]>())!);
        Assert.Equal("2", latest.Configuration.InstructionsVersion);
        Assert.Equal("true", versions.Headers.GetValues("X-Has-More").Single());
        using var earlier = await admin.SendAsync(HttpMethod.Get, path + "/versions?limit=1&offset=1");
        var oldest = Assert.Single((await earlier.Content.ReadFromJsonAsync<AgentVersionResponse[]>())!);
        Assert.Equal("1", oldest.Configuration.InstructionsVersion);
        using (var historical = await admin.SendAsync(HttpMethod.Get, path + $"/versions/{oldest.Id}"))
            Assert.Equal(request.SystemInstructions, (await historical.Content.ReadFromJsonAsync<AgentVersionResponse>())!.Configuration.SystemInstructions);

        using var another = await admin.SendAsync(HttpMethod.Post, "/api/admin/agents", body);
        var otherId = (await another.Content.ReadFromJsonAsync<AgentConfigurationResponse>())!.Id;
        await Error(admin, HttpMethod.Get, $"/api/admin/agents/{otherId}/versions/{oldest.Id}", null, 404);
        using (var page = await admin.SendAsync(HttpMethod.Get, "/api/admin/agents?limit=1"))
        {
            Assert.Single((await page.Content.ReadFromJsonAsync<AgentConfigurationResponse[]>())!);
            Assert.Equal("true", page.Headers.GetValues("X-Has-More").Single());
        }
        foreach (var invalid in new[] { "{}", body.Replace("\"model\":{", "\"model\":null,\"ignoredModel\":{"), JsonSerializer.Serialize(request with { Name = "   " }),
            JsonSerializer.Serialize(request with { AllowedTools = [" "] }), JsonSerializer.Serialize(request with { Model = request.Model with { ContextTokens = 0 } }) })
            await Error(admin, HttpMethod.Put, path, invalid, 400);
        var missingReference = request with { KnowledgeSourceIds = [Guid.NewGuid()] };
        await Error(admin, HttpMethod.Put, path, JsonSerializer.Serialize(missingReference), 409);
        await using (var database = isolated.CreateContext()) Assert.Equal(2, await database.AgentVersions.CountAsync(version => version.AgentId == first.Id));
        using (var csrf = await admin.SendAsync(HttpMethod.Put, path, body, csrf: false)) Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        foreach (var user in users.Skip(1))
        {
            await using var host = await Start(user);
            foreach (var (method, url, payload) in new[]
            {
                (HttpMethod.Get, "/api/admin/agents", (string?)null), (HttpMethod.Get, path, null),
                (HttpMethod.Get, path + "/versions", null), (HttpMethod.Get, path + $"/versions/{oldest.Id}", null),
                (HttpMethod.Post, "/api/admin/agents", body), (HttpMethod.Put, path, body), (HttpMethod.Delete, path, null)
            }) await Error(host, method, url, payload, 403);
        }
        await using (var database = isolated.CreateContext())
        {
            database.Chats.Add(new() { UserId = users[1].Id, AgentId = first.Id, AgentVersionId = oldest.Id, Title = "pinned", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow });
            await database.SaveChangesAsync();
        }
        await Error(admin, HttpMethod.Delete, path, null, 409);
        using (var disable = await admin.SendAsync(HttpMethod.Put, path, JsonSerializer.Serialize(request with { Status = AgentStatus.Disabled }))) Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        await using (var database = isolated.CreateContext()) Assert.Equal(oldest.Id, (await database.Chats.SingleAsync()).AgentVersionId);

        // The entire physical deletion, including versions/ACL, must roll back when audit fails.
        await using (var database = isolated.CreateContext()) await database.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events ADD CONSTRAINT deny_agent_delete_audit CHECK (\"Action\" <> 'agent.deleted')");
        await Error(admin, HttpMethod.Delete, $"/api/admin/agents/{otherId}", null, 500);
        await using (var database = isolated.CreateContext())
        {
            Assert.True(await database.Agents.AnyAsync(agent => agent.Id == otherId));
            Assert.Equal(1, await database.AgentVersions.CountAsync(version => version.AgentId == otherId));
            Assert.True(await database.AgentUserAccess.AnyAsync(access => access.AgentId == otherId));
            Assert.True(await database.Set<AgentVersionKnowledgeSource>().AnyAsync(link => link.KnowledgeSourceId == sourceId && database.AgentVersions.Any(version => version.Id == link.AgentVersionId && version.AgentId == otherId)));
            await database.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events DROP CONSTRAINT deny_agent_delete_audit");
        }
        using (var deleted = await admin.SendAsync(HttpMethod.Delete, $"/api/admin/agents/{otherId}")) Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await Error(admin, HttpMethod.Get, $"/api/admin/agents/{otherId}", null, 404);
        await Error(admin, HttpMethod.Delete, $"/api/admin/agents/{otherId}", null, 404);
        await using (var database = isolated.CreateContext())
        {
            Assert.False(await database.AgentVersions.AnyAsync(version => version.AgentId == otherId));
            Assert.True(await database.KnowledgeSources.AnyAsync(source => source.Id == sourceId));
            Assert.True(await database.AuditEvents.AnyAsync(entry => entry.Action == "agent.deleted" && entry.EntityId == otherId.ToString()));
        }
        Assert.Equal(0, admin.Generator.Calls);
    }
    private static async Task Error(Host host, HttpMethod method, string path, string? body, int status)
    {
        using var response = await host.SendAsync(method, path, body);
        Assert.Equal(status, (int)response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("PRIVATE_UPDATED_INSTRUCTIONS", text); Assert.DoesNotContain("AGENT_ADMIN_TEST_PASSWORD", text);
        var error = JsonNode.Parse(text)!;
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), error["requestId"]!.GetValue<string>());
    }
    private static AppUser User(string role)
    {
        var user = new AppUser { Username = role, NormalizedUsername = role.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "AGENT_ADMIN_TEST_PASSWORD"); return user;
    }
}
