using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Administration;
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
public sealed class PostgresAccessAdministrationHttpTests
{
    [PostgreSqlFact]
    public async Task RoleRoutePersistsAuditsRevokesCookiesAndProtectsLastAdministrator()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var admin = await fixture.HostAsync();
        await using var target = await fixture.HostAsync();
        await LoginAsync(admin, fixture.Admin);
        await LoginAsync(target, fixture.Target);
        admin.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", "AdminUsers_SetRole.success");
        using var changed = await admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{fixture.Target.Id}/role", """{"roleId":"knowledge_admin"}""");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.False(changed.Headers.Contains("X-API-Implementation"));
        var user = await changed.Content.ReadFromJsonAsync<UserResponse>();
        Assert.Equal(fixture.Target.Id, user!.Id); Assert.Equal("knowledge_admin", user.Role);
        await AssertSuccessSchemaAsync(admin, changed, "/api/admin/users/{userId}/role");
        using var oldCookie = await target.SendAsync(HttpMethod.Get, "/api/auth/me");
        await AssertErrorAsync(target, oldCookie, 401, "authentication_required");
        using var last = await admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{fixture.Admin.Id}/role", """{"roleId":"user"}""");
        await AssertErrorAsync(admin, last, 409, "last_administrator");
        using var missing = await admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{Guid.NewGuid()}/role", """{"roleId":"user"}""");
        await AssertErrorAsync(admin, missing, 404, "user_not_found");
        foreach (var body in new[] { "{}", """{"roleId":"ADMIN"}""", """{"roleId":"unknown"}""", """{"roleId":null}""" })
        {
            using var invalid = await admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{fixture.Target.Id}/role", body);
            await AssertErrorAsync(admin, invalid, 400, "validation_failed");
        }
        await using (var context = fixture.Database.CreateContext())
        {
            Assert.Equal("knowledge_admin", (await context.Users.SingleAsync(item => item.Id == fixture.Target.Id)).Role);
            Assert.False(await context.AuthSessions.AnyAsync(session => session.UserId == fixture.Target.Id));
            var audit = await context.AuditEvents.SingleAsync();
            Assert.Equal("user.role_changed", audit.Action); Assert.Equal(admin.RequestId, audit.RequestId);
            Assert.Equal(fixture.Admin.Id, audit.ActorUserId);
        }
        using var promote = await admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{fixture.Target.Id}/role", """{"roleId":"admin"}""");
        Assert.Equal(HttpStatusCode.OK, promote.StatusCode);
        using var demoteSelf = await admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{fixture.Admin.Id}/role", """{"roleId":"user"}""");
        Assert.Equal(HttpStatusCode.OK, demoteSelf.StatusCode);
        Assert.Equal("user", (await demoteSelf.Content.ReadFromJsonAsync<UserResponse>())!.Role);
        using var revokedSelf = await admin.SendAsync(HttpMethod.Get, "/api/auth/me");
        await AssertErrorAsync(admin, revokedSelf, 401, "authentication_required");
    }

    [PostgreSqlFact]
    public async Task MembersRouteChangesActualAccessAndRejectsInvalidOrMissingReferences()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var admin = await fixture.HostAsync();
        await LoginAsync(admin, fixture.Admin);
        AgentVersion agent;
        await using (var context = fixture.Database.CreateContext())
            agent = await new AgentConfigurationService(new EfAgentConfigurationStore(context)).SaveAsync(fixture.Admin.Id, null,
                PostgresAgentConfigurationTests.Request([], [fixture.Group.Id], []), "http-agent", default);
        using var changed = await admin.SendAsync(HttpMethod.Put, $"/api/admin/groups/{fixture.Group.Id}/members",
            $$"""{"userIds":["{{fixture.Target.Id}}","{{fixture.Target.Id}}"]}""");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.False(changed.Headers.Contains("X-API-Implementation"));
        var group = await changed.Content.ReadFromJsonAsync<GroupResponse>();
        Assert.Equal(fixture.Group.Name, group!.Name); Assert.Equal(new[] { fixture.Target.Id }, group.UserIds);
        await AssertSuccessSchemaAsync(admin, changed, "/api/admin/groups/{groupId}/members");
        await using (var context = fixture.Database.CreateContext())
            Assert.NotNull(await new EfAgentConfigurationStore(context).GetAvailableAsync(fixture.Target.Id, agent.AgentId, default));
        using var missing = await admin.SendAsync(HttpMethod.Put, $"/api/admin/groups/{fixture.Group.Id}/members",
            $$"""{"userIds":["{{Guid.NewGuid()}}"]}""");
        await AssertErrorAsync(admin, missing, 404, "not_found");
        using var missingGroup = await admin.SendAsync(HttpMethod.Put, $"/api/admin/groups/{Guid.NewGuid()}/members", """{"userIds":[]}""");
        await AssertErrorAsync(admin, missingGroup, 404, "not_found");
        foreach (var body in new[] { "{}", """{"userIds":null}""", """{"userIds":["00000000-0000-0000-0000-000000000000"]}""", """{"userIds":["not-a-guid"]}""" })
        {
            using var invalid = await admin.SendAsync(HttpMethod.Put, $"/api/admin/groups/{fixture.Group.Id}/members", body);
            await AssertErrorAsync(admin, invalid, 400, "validation_failed");
        }
        await using (var context = fixture.Database.CreateContext())
            Assert.Equal(fixture.Target.Id, (await context.GroupMemberships.SingleAsync()).UserId);
        using var cleared = await admin.SendAsync(HttpMethod.Put, $"/api/admin/groups/{fixture.Group.Id}/members", """{"userIds":[]}""");
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Empty((await cleared.Content.ReadFromJsonAsync<GroupResponse>())!.UserIds);
        await using (var context = fixture.Database.CreateContext())
        {
            Assert.Null(await new EfAgentConfigurationStore(context).GetAvailableAsync(fixture.Target.Id, agent.AgentId, default));
            Assert.Equal(2, await context.AuditEvents.CountAsync(entry => entry.Action == "group.members_replaced"));
        }
    }

    [PostgreSqlFact]
    public async Task AnonymousOtherRolesAndMissingCsrfCannotInvokeEitherCommand()
    {
        await using var fixture = await Fixture.CreateAsync();
        var rolePath = $"/api/admin/users/{fixture.Target.Id}/role";
        var memberPath = $"/api/admin/groups/{fixture.Group.Id}/members";
        foreach (var user in fixture.Users)
        {
            await using var host = await fixture.HostAsync();
            using var anonymous = await host.SendAsync(HttpMethod.Put, rolePath, """{"roleId":"admin"}""");
            await AssertErrorAsync(host, anonymous, 401, "authentication_required");
            using var anonymousMembers = await host.SendAsync(HttpMethod.Put, memberPath, """{"userIds":[]}""");
            await AssertErrorAsync(host, anonymousMembers, 401, "authentication_required");
            await LoginAsync(host, user);
            var status = user.Role == "admin" ? 400 : 403;
            var code = user.Role == "admin" ? "invalid_csrf_token" : "access_denied";
            using var role = await host.SendAsync(HttpMethod.Put, rolePath, """{"roleId":"admin"}""", csrf: false);
            await AssertErrorAsync(host, role, status, code);
            using var members = await host.SendAsync(HttpMethod.Put, memberPath, """{"userIds":[]}""", csrf: false);
            await AssertErrorAsync(host, members, status, code);
        }
        await using var context = fixture.Database.CreateContext();
        Assert.Equal("user", (await context.Users.SingleAsync(item => item.Id == fixture.Target.Id)).Role);
        Assert.Empty(await context.GroupMemberships.ToArrayAsync());
        Assert.Empty(await context.AuditEvents.ToArrayAsync());
    }

    private static async Task LoginAsync(Host host, AppUser user)
    {
        using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login",
            $$"""{"username":"{{user.Username}}","password":"http-audit-password"}""");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task AssertErrorAsync(Host host, HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        var error = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal(code, error["code"]!.GetValue<string>());
        Assert.Equal(host.RequestId, error["requestId"]!.GetValue<string>());
        foreach (var field in new[] { "stackTrace", "exception", "detail" }) Assert.Null(error[field]);
    }

    private static async Task AssertSuccessSchemaAsync(Host host, HttpResponseMessage response, string path)
    {
        var document = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        var schema = document["paths"]![path]!["put"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!;
        HttpContractSchema.AssertValid(HttpContractSchema.BuildSchema(document, schema), JsonNode.Parse(await response.Content.ReadAsStringAsync()));
        var fixtures = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/fixtures.json"))!;
        Assert.Null(fixtures["paths"]![path]);
    }

    private sealed class Fixture(Database database) : IAsyncDisposable
    {
        public Database Database { get; } = database;
        public AppUser Admin { get; } = User("admin");
        public AppUser Target { get; } = User("user");
        public AppGroup Group { get; } = new() { Name = "Existing group" };
        public AppUser[] Users { get; private set; } = [];
        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture(await Database.CreateAsync());
            try
            {
                await using var context = fixture.Database.CreateContext();
                await context.Database.MigrateAsync();
                fixture.Users = [fixture.Admin, fixture.Target, User("department_head"), User("knowledge_admin"), User("auditor")];
                var hasher = new UserPasswordHasher();
                foreach (var user in fixture.Users) user.PasswordHash = hasher.Hash(user, "http-audit-password");
                context.Users.AddRange(fixture.Users);
                context.Groups.Add(fixture.Group);
                await context.SaveChangesAsync();
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }
        public Task<Host> HostAsync() => Host.StartAsync(configureServices: services =>
        {
            services.AddScoped(_ => Database.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddSingleton(new ApiFixtureOptions(true)); // Real commands must work even with fixture mode enabled.
        });
        private static AppUser User(string role) => new() { Username = "http-" + role, NormalizedUsername = ("http-" + role).ToUpperInvariant(), Role = role };
        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}
