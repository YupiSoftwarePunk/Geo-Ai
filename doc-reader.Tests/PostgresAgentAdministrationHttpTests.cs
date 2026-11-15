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

    [PostgreSqlFact]
    public async Task ProfilesCreateAuditedDraftsWithExplicitDifferentSourcesAndSharedModel()
    {
        await using var isolated = await Database.CreateAsync();
        var admin = User("admin"); var reader = User("user");
        Guid generalSource, geologySource;
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync(); database.Users.AddRange(admin, reader); await database.SaveChangesAsync();
            var sources = new doc_reader.Application.Services.KnowledgeSourceService(new EfKnowledgeSourceStore(database));
            generalSource = (await sources.SaveAsync(admin.Id, null, "general", "", true, [], [], "profile-seed", default)).Id;
            geologySource = (await sources.SaveAsync(admin.Id, null, "geology", "", true, [], [], "profile-seed", default)).Id;
        }
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddSingleton(TestPromptLimits.AgentModels);
            services.AddScoped(_ => isolated.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
            services.AddScoped<IAgentChatStore, EfAgentChatStore>();
            services.AddScoped<IChatStore, EfChatStore>();
        });
        using (var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = admin.Username, password = "AGENT_ADMIN_TEST_PASSWORD" })))
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        async Task<AgentConfigurationResponse> Create(string profile, Guid source)
        {
            var body = JsonSerializer.Serialize(new { model = new { model = "shared-local" }, knowledgeSourceIds = new[] { source }, access = new { userIds = new[] { reader.Id }, groupIds = Array.Empty<Guid>() } });
            using var response = await host.SendAsync(HttpMethod.Post, "/api/admin/agents/profiles/" + profile, body);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<AgentConfigurationResponse>())!;
        }
        var general = await Create("general", generalSource);
        var geologist = await Create("geologist", geologySource);
        Assert.NotEqual(general.Id, geologist.Id);
        Assert.Equal(AgentStatus.Draft, general.Status); Assert.Equal(AgentStatus.Draft, geologist.Status);
        Assert.Equal("1", general.InstructionsVersion); Assert.Equal("1", geologist.InstructionsVersion);
        Assert.Equal(admin.Id, general.UpdatedByUserId); Assert.Equal(admin.Id, geologist.UpdatedByUserId);
        Assert.Equal("shared-local", general.Model.Model); Assert.Equal(general.Model, geologist.Model);
        Assert.Equal(new[] { generalSource }, general.KnowledgeSourceIds);
        Assert.Equal(new[] { geologySource }, geologist.KnowledgeSourceIds);
        Assert.Contains("координаты", geologist.SystemInstructions);
        await using var check = isolated.CreateContext();
        Assert.Equal(2, await check.AuditEvents.CountAsync(entry => entry.EntityType == "agent" && entry.ActorUserId == admin.Id));
        Assert.Equal(2, await check.AgentVersions.CountAsync(version => version.AgentId == general.Id || version.AgentId == geologist.Id));
        Assert.True(await check.Set<AgentGroundingPolicy>().AnyAsync(policy => policy.AgentId == general.Id));
        Assert.True(await check.Set<AgentGroundingPolicy>().AnyAsync(policy => policy.AgentId == geologist.Id));
        using (var update = await host.SendAsync(HttpMethod.Put, $"/api/admin/agents/{geologist.Id}/access", """{"access":{"userIds":[],"groupIds":[]}}"""))
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        await using var verify = isolated.CreateContext();
        Assert.True(await verify.Set<AgentGroundingPolicy>().AnyAsync(policy => policy.AgentId == geologist.Id));
        var ordinary = PostgresAgentConfigurationTests.Request([reader.Id], [], [generalSource]);
        using var created = await host.SendAsync(HttpMethod.Post, "/api/admin/agents", JsonSerializer.Serialize(ordinary, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ordinaryId = (await created.Content.ReadFromJsonAsync<AgentConfigurationResponse>())!.Id;
        var ordinaryPath = $"/api/admin/agents/{ordinaryId}";
        using (var enable = await host.SendAsync(HttpMethod.Put, ordinaryPath, JsonSerializer.Serialize(ordinary with { RequiresDocumentGrounding = true }, new JsonSerializerOptions(JsonSerializerDefaults.Web))))
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        using (var downgrade = await host.SendAsync(HttpMethod.Put, ordinaryPath, JsonSerializer.Serialize(ordinary, new JsonSerializerOptions(JsonSerializerDefaults.Web))))
            Assert.Equal(HttpStatusCode.OK, downgrade.StatusCode);
        await using var protectedCheck = isolated.CreateContext();
        Assert.True(await protectedCheck.Set<AgentGroundingPolicy>().AnyAsync(policy => policy.AgentId == ordinaryId));
        using var legacyCreated = await host.SendAsync(HttpMethod.Post, "/api/admin/agents", JsonSerializer.Serialize(ordinary, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var legacyId = (await legacyCreated.Content.ReadFromJsonAsync<AgentConfigurationResponse>())!.Id;
        await using (var database = isolated.CreateContext())
        {
            var version = await database.AgentVersions.SingleAsync(item => item.AgentId == legacyId);
            database.Chats.Add(new Chat { UserId = reader.Id, AgentId = legacyId, AgentVersionId = version.Id, Title = "existing", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow });
            await database.SaveChangesAsync();
        }
        using (var conflict = await host.SendAsync(HttpMethod.Put, $"/api/admin/agents/{legacyId}", JsonSerializer.Serialize(ordinary with { RequiresDocumentGrounding = true }, new JsonSerializerOptions(JsonSerializerDefaults.Web))))
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        await using var legacyCheck = isolated.CreateContext();
        Assert.False(await legacyCheck.Set<AgentGroundingPolicy>().AnyAsync(policy => policy.AgentId == legacyId));
    }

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
                services.AddSingleton(TestPromptLimits.AgentModels);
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
        var suppliedMetadata = JsonNode.Parse(body)!;
        var forgedId = Guid.NewGuid();
        suppliedMetadata["id"] = forgedId.ToString();
        suppliedMetadata["instructionsVersion"] = "999";
        suppliedMetadata["updatedByUserId"] = users[1].Id.ToString();
        suppliedMetadata["updatedAtUtc"] = "2000-01-01T00:00:00Z";
        body = suppliedMetadata.ToJsonString();
        var missingStatus = JsonNode.Parse(body)!;
        missingStatus.AsObject().Remove("status");
        await Error(admin, HttpMethod.Post, "/api/admin/agents", missingStatus.ToJsonString(), 400);
        var beforeCreate = DateTimeOffset.UtcNow;
        using var created = await admin.SendAsync(HttpMethod.Post, "/api/admin/agents", body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.False(created.Headers.Contains("X-API-Implementation"));
        var first = (await created.Content.ReadFromJsonAsync<AgentConfigurationResponse>())!;
        var path = $"/api/admin/agents/{first.Id}";
        Assert.Equal(path, created.Headers.Location!.AbsolutePath);
        Assert.Equal("1", first.InstructionsVersion); Assert.Equal(users[0].Id, first.UpdatedByUserId);
        Assert.NotEqual(forgedId, first.Id);
        Assert.InRange(first.UpdatedAtUtc, beforeCreate, DateTimeOffset.UtcNow);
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
        var oversizedBudgets = new[]
        {
            request.Model with { ContextTokens = TestPromptLimits.AgentModels.ContextWindow + 1 },
            request.Model with { MaxOutputTokens = TestPromptLimits.AgentModels.OutputTokens + 1 }
        };
        foreach (var budget in oversizedBudgets)
        {
            using var invalid = await admin.SendAsync(HttpMethod.Put, path, JsonSerializer.Serialize(request with { Model = budget }));
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var error = JsonNode.Parse(await invalid.Content.ReadAsStringAsync())!;
            Assert.Equal("context_limit_exceeded", error["code"]!.GetValue<string>());
        }
        var missingReference = request with { KnowledgeSourceIds = [Guid.NewGuid()] };
        await Error(admin, HttpMethod.Put, path, JsonSerializer.Serialize(missingReference), 409);
        await using (var database = isolated.CreateContext()) Assert.Equal(2, await database.AgentVersions.CountAsync(version => version.AgentId == first.Id));

        // Failed audit must roll back both a new agent and changes to versions, source links and live ACL.
        int auditCount;
        await using (var database = isolated.CreateContext())
        {
            auditCount = await database.AuditEvents.CountAsync();
            await database.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events ADD CONSTRAINT deny_agent_save_audit CHECK (\"Action\" <> 'agent.configuration_saved') NOT VALID");
        }
        var rejected = request with
        {
            SystemInstructions = "PRIVATE_REJECTED_CONFIGURATION",
            Model = new("rejected-model", 2048, 0.1, 128),
            ResponseFormat = "rejected-format",
            AllowedTools = [],
            KnowledgeSourceIds = [],
            Access = new([users[2].Id], [])
        };
        var rejectedBody = JsonSerializer.Serialize(rejected);
        await Error(admin, HttpMethod.Post, "/api/admin/agents", rejectedBody, 500);
        await Error(admin, HttpMethod.Put, path, rejectedBody, 500);
        await using (var database = isolated.CreateContext())
        {
            Assert.Equal(2, await database.Agents.CountAsync());
            Assert.Equal(3, await database.AgentVersions.CountAsync());
            Assert.Equal(auditCount, await database.AuditEvents.CountAsync());
            var unchanged = await database.AgentVersions.Include(version => version.KnowledgeSources)
                .Where(version => version.AgentId == first.Id).OrderByDescending(version => version.Number).FirstAsync();
            Assert.Equal(2, unchanged.Number);
            Assert.Equal("PRIVATE_UPDATED_INSTRUCTIONS", unchanged.SystemInstructions);
            Assert.Equal(request.Model.Model, unchanged.Model);
            Assert.Equal(request.ResponseFormat, unchanged.ResponseFormat);
            Assert.Equal(request.AllowedTools.Distinct().Order(), unchanged.AllowedTools);
            Assert.Equal(sourceId, Assert.Single(unchanged.KnowledgeSources).KnowledgeSourceId);
            Assert.Equal(users[1].Id, (await database.AgentUserAccess.SingleAsync(access => access.AgentId == first.Id)).UserId);
            Assert.Empty(await database.AgentGroupAccess.Where(access => access.AgentId == first.Id).ToArrayAsync());
            await database.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events DROP CONSTRAINT deny_agent_save_audit");
        }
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
        Assert.DoesNotContain("PRIVATE_REJECTED_CONFIGURATION", text);
        var error = JsonNode.Parse(text)!;
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), error["requestId"]!.GetValue<string>());
    }
    private static AppUser User(string role)
    {
        var user = new AppUser { Username = role, NormalizedUsername = role.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "AGENT_ADMIN_TEST_PASSWORD"); return user;
    }
}
