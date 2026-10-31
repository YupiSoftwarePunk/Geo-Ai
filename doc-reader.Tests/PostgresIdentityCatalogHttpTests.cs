using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Services;
using doc_reader.Domain.Authorization;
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
public sealed class PostgresIdentityCatalogHttpTests
{
    [PostgreSqlFact] public Task WithFixtures() => Verify(true);
    [PostgreSqlFact] public Task WithoutFixtures() => Verify(false);
    private static async Task Verify(bool enabled)
    {
        await using var isolated = await Database.CreateAsync();
        var users = SystemRoles.All.Select(role =>
        {
            var user = new AppUser { Username = role, NormalizedUsername = role.ToUpperInvariant(), Role = role };
            user.PasswordHash = new UserPasswordHasher().Hash(user, "IDENTITY_CATALOG_TEST_PASSWORD"); return user;
        }).ToArray();
        var administrator = users.Single(user => user.Role == "admin"); var member = users.Single(user => user.Role == "user");
        await using (var db = isolated.CreateContext()) { await db.Database.MigrateAsync(); db.Users.AddRange(users); await db.SaveChangesAsync(); }
        async Task<Host> Start(AppUser user)
        {
            var host = await Host.StartAsync(configureServices: services =>
            {
                services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
                services.AddScoped<IIdentityCatalogStore, EfIdentityCatalogStore>(); services.AddSingleton(new ApiFixtureOptions(enabled));
            });
            using var anonymous = await host.SendAsync(HttpMethod.Get, "/api/admin/groups"); Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", Body(new { username = user.Username, password = "IDENTITY_CATALOG_TEST_PASSWORD" }));
            Assert.Equal(HttpStatusCode.OK, login.StatusCode); return host;
        }
        foreach (var user in users.Where(user => user.Role != "admin"))
        {
            await using var denied = await Start(user);
            foreach (var command in new[] { (HttpMethod.Get, "/api/admin/groups", (string?)null), (HttpMethod.Get, "/api/admin/roles", null),
                (HttpMethod.Get, $"/api/admin/groups/{Guid.NewGuid()}", null), (HttpMethod.Post, "/api/admin/groups", Body(new { name = "test" })),
                (HttpMethod.Put, $"/api/admin/groups/{Guid.NewGuid()}", Body(new { name = "test" })), (HttpMethod.Delete, $"/api/admin/groups/{Guid.NewGuid()}", null) })
                await Error(denied, command.Item1, command.Item2, command.Item3, 403);
        }
        await using var admin = await Start(administrator);
        var roles = new List<RoleResponse>();
        for (var offset = 0; offset < 5; offset += 2)
        {
            using var response = await admin.SendAsync(HttpMethod.Get, $"/api/admin/roles?offset={offset}&limit=2");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.False(response.Headers.Contains("X-API-Implementation"));
            roles.AddRange((await response.Content.ReadFromJsonAsync<RoleResponse[]>())!);
            Assert.Equal(offset < 4 ? "true" : "false", response.Headers.GetValues("X-Has-More").Single());
        }
        Assert.Equal(SystemRoles.All.Order(StringComparer.Ordinal), roles.Select(role => role.Id));
        async Task<GroupResponse> Create(string name)
        {
            using var response = await admin.SendAsync(HttpMethod.Post, "/api/admin/groups", Body(new { name, userIds = new[] { member.Id }, actorId = member.Id }));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode); Assert.False(response.Headers.Contains("X-API-Implementation"));
            var group = (await response.Content.ReadFromJsonAsync<GroupResponse>())!; Assert.Empty(group.UserIds);
            Assert.Equal($"/api/admin/groups/{group.Id}", response.Headers.Location!.AbsolutePath); return group;
        }
        var first = await Create(" first "); var second = await Create("second"); Assert.Equal("first", first.Name);
        var ordered = new[] { first.Id, second.Id }.Order().ToArray();
        for (var offset = 0; offset < 2; offset++)
        {
            using var response = await admin.SendAsync(HttpMethod.Get, $"/api/admin/groups?limit=1&offset={offset}");
            Assert.Equal(ordered[offset], Assert.Single((await response.Content.ReadFromJsonAsync<GroupResponse[]>())!).Id);
            Assert.Equal(offset == 0 ? "true" : "false", response.Headers.GetValues("X-Has-More").Single());
        }
        foreach (var id in new[] { Guid.NewGuid(), member.Id })
        {
            await Error(admin, HttpMethod.Get, $"/api/admin/groups/{id}", null, 404);
            await Error(admin, HttpMethod.Put, $"/api/admin/groups/{id}", Body(new { name = "test" }), 404);
            await Error(admin, HttpMethod.Delete, $"/api/admin/groups/{id}", null, 404);
        }
        foreach (var body in new[] { "{}", Body(new { name = " " }) }) await Error(admin, HttpMethod.Post, "/api/admin/groups", body, 400);
        using (var csrf = await admin.SendAsync(HttpMethod.Post, "/api/admin/groups", Body(new { name = "csrf" }), csrf: false)) Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        using (var members = await admin.SendAsync(HttpMethod.Put, $"/api/admin/groups/{first.Id}/members", Body(new { userIds = new[] { member.Id } }))) Assert.Equal(HttpStatusCode.OK, members.StatusCode);
        using (var update = await admin.SendAsync(HttpMethod.Put, $"/api/admin/groups/{first.Id}", Body(new { name = " renamed ", userIds = Array.Empty<Guid>() })))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode); var group = (await update.Content.ReadFromJsonAsync<GroupResponse>())!;
            Assert.Equal("renamed", group.Name); Assert.Equal(member.Id, Assert.Single(group.UserIds));
        }
        await using (var db = isolated.CreateContext()) await db.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events ADD CONSTRAINT deny_group_audit CHECK (\"Action\" NOT IN ('group.updated','group.deleted','group.created')) NOT VALID");
        await Error(admin, HttpMethod.Put, $"/api/admin/groups/{first.Id}", Body(new { name = "must roll back" }), 500);
        await Error(admin, HttpMethod.Delete, $"/api/admin/groups/{first.Id}", null, 500);
        await Error(admin, HttpMethod.Post, "/api/admin/groups", Body(new { name = "must roll back" }), 500);
        await using (var db = isolated.CreateContext())
        {
            Assert.Equal(2, await db.Groups.CountAsync()); Assert.Equal("renamed", (await db.Groups.SingleAsync(g => g.Id == first.Id)).Name);
            Assert.True(await db.GroupMemberships.AnyAsync(m => m.GroupId == first.Id && m.UserId == member.Id));
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events DROP CONSTRAINT deny_group_audit");
            db.KnowledgeSources.Add(new() { UpdatedByUserId = administrator.Id, Name = "source", Groups = [new() { GroupId = first.Id }] }); await db.SaveChangesAsync();
        }
        await Error(admin, HttpMethod.Delete, $"/api/admin/groups/{first.Id}", null, 409);
        await using (var db = isolated.CreateContext())
        {
            await db.KnowledgeSourceGroupAccess.Where(a => a.GroupId == first.Id).ExecuteDeleteAsync();
            db.Documents.Add(new() { OwnerId = member.Id, RelativePath = "private.txt", ContentHash = new string('a', 64), Groups = [new() { GroupId = first.Id }] }); await db.SaveChangesAsync();
        }
        await Error(admin, HttpMethod.Delete, $"/api/admin/groups/{first.Id}", null, 409);
        await using (var db = isolated.CreateContext())
        {
            await db.DocumentGroupAccess.Where(a => a.GroupId == first.Id).ExecuteDeleteAsync();
            var entry = new AuditEvent { Action = "test.event" }; db.AuditEvents.Add(entry); db.AuditGroupAccess.Add(new() { AuditEventId = entry.Id, GroupId = first.Id }); await db.SaveChangesAsync();
        }
        await Error(admin, HttpMethod.Delete, $"/api/admin/groups/{first.Id}", null, 409);
        await using (var db = isolated.CreateContext())
        {
            await db.AuditGroupAccess.Where(a => a.GroupId == first.Id).ExecuteDeleteAsync();
            await new AgentConfigurationService(new EfAgentConfigurationStore(db)).SaveAsync(administrator.Id, null, PostgresAgentConfigurationTests.Request([], [first.Id], []), "group-agent-reference", default);
        }
        await Error(admin, HttpMethod.Delete, $"/api/admin/groups/{first.Id}", null, 409);
        await using (var db = isolated.CreateContext()) await db.AgentGroupAccess.Where(a => a.GroupId == first.Id).ExecuteDeleteAsync();
        using (var deleted = await admin.SendAsync(HttpMethod.Delete, $"/api/admin/groups/{first.Id}")) Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await Error(admin, HttpMethod.Get, $"/api/admin/groups/{first.Id}", null, 404);
        await Error(admin, HttpMethod.Delete, $"/api/admin/groups/{first.Id}", null, 404);
        await using (var db = isolated.CreateContext())
        {
            Assert.False(await db.GroupMemberships.AnyAsync(m => m.GroupId == first.Id));
            Assert.True(await db.AuditEvents.AnyAsync(e => e.Action == "group.deleted" && e.ActorUserId == administrator.Id && e.EntityId == first.Id.ToString()));
        }
        Assert.Equal(0, admin.Generator.Calls);
    }
    private static string Body(object value) => JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static async Task Error(Host host, HttpMethod method, string path, string? body, int status)
    {
        using var response = await host.SendAsync(method, path, body); Assert.Equal(status, (int)response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(); Assert.DoesNotContain("IDENTITY_CATALOG_TEST_PASSWORD", text);
        using var json = JsonDocument.Parse(text); Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), json.RootElement.GetProperty("requestId").GetString());
    }
}
