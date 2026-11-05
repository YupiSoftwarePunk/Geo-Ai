using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Administration;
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
public sealed class PostgresAccessAdministrationHttpTests
{
    [PostgreSqlFact]
    public async Task AclRoutesPersistIndependentAssignmentsWithoutReturningResourceContent()
    {
        await using var fixture = await Fixture.CreateAsync();
        var resources = await fixture.SeedResourcesAsync();
        var manager = fixture.Users.Single(user => user.Role == "knowledge_admin");
        var auditor = fixture.Users.Single(user => user.Role == "auditor");
        await using var admin = await fixture.HostAsync();
        await LoginAsync(admin, fixture.Admin);
        admin.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", "AdminDocuments_SetAccess.success");
        foreach (var route in resources.Routes)
        {
            admin.RequestId = "acl-" + route.Kind;
            var reader = route.Kind == "audit" ? auditor : manager;
            using var response = await admin.SendAsync(HttpMethod.Put, route.Path,
                JsonSerializer.Serialize(new { access = new { userIds = new[] { reader.Id, reader.Id }, groupIds = new[] { fixture.Group.Id, fixture.Group.Id } } }));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(response.Headers.Contains("X-API-Implementation"));
            var access = await response.Content.ReadFromJsonAsync<AccessPolicy>();
            Assert.Equal(new[] { reader.Id }, access!.UserIds);
            Assert.Equal(new[] { fixture.Group.Id }, access.GroupIds);
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            Assert.Equal(new[] { "groupIds", "userIds" }, body.AsObject().Select(property => property.Key).Order().ToArray());
            await AssertSuccessSchemaAsync(admin, response, route.Template);
            await using var check = fixture.Database.CreateContext();
            Assert.Equal(fixture.Admin.Id, (await check.AuditEvents.SingleAsync(entry => entry.RequestId == admin.RequestId)).ActorUserId);
        }
        await using (var check = fixture.Database.CreateContext())
        {
            Assert.NotNull(await new EfAgentConfigurationStore(check).GetAvailableAsync(manager.Id, resources.Agent.AgentId, default));
            Assert.True(await new EfKnowledgeSourceStore(check).CanManageAsync(manager.Id, resources.Source.Id, default));
            Assert.Single(await new EfDocumentCatalogStore(check).ReadableAsync(manager.Id, default));
            Assert.Equal(resources.Event.Id, Assert.Single(await new EfAuditStore(check).ReadAssignedAsync(auditor.Id, 0, 100, default)).Id);
            Assert.Empty(await new EfAuditStore(check).ReadAssignedAsync(fixture.Admin.Id, 0, 100, default));
        }
        foreach (var route in resources.Routes)
        {
            using var cleared = await admin.SendAsync(HttpMethod.Put, route.Path, """{"access":{"userIds":[],"groupIds":[]}}""");
            Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
            Assert.Empty((await cleared.Content.ReadFromJsonAsync<AccessPolicy>())!.UserIds);
            await using var check = fixture.Database.CreateContext();
            switch (route.Kind)
            {
                case "agent":
                    Assert.Null(await new EfAgentConfigurationStore(check).GetAvailableAsync(manager.Id, resources.Agent.AgentId, default));
                    Assert.True(await new EfKnowledgeSourceStore(check).CanManageAsync(manager.Id, resources.Source.Id, default));
                    Assert.Single(await new EfDocumentCatalogStore(check).ReadableAsync(manager.Id, default));
                    break;
                case "source":
                    Assert.False(await new EfKnowledgeSourceStore(check).CanManageAsync(manager.Id, resources.Source.Id, default));
                    Assert.Single(await new EfDocumentCatalogStore(check).ReadableAsync(manager.Id, default));
                    break;
                case "document":
                    Assert.Empty(await new EfDocumentCatalogStore(check).ReadableAsync(manager.Id, default));
                    Assert.Single(await new EfDocumentCatalogStore(check).ReadableAsync(fixture.Admin.Id, default)); // Ownership remains.
                    Assert.Single(await new EfAuditStore(check).ReadAssignedAsync(auditor.Id, 0, 100, default));
                    break;
                case "audit": Assert.Empty(await new EfAuditStore(check).ReadAssignedAsync(auditor.Id, 0, 100, default)); break;
            }
        }
    }

    [PostgreSqlFact]
    public async Task AclRoutesRejectAnonymousNonAdministratorsAndMissingCsrf()
    {
        await using var fixture = await Fixture.CreateAsync();
        var resources = await fixture.SeedResourcesAsync();
        foreach (var user in fixture.Users)
        {
            await using var host = await fixture.HostAsync();
            foreach (var route in resources.Routes)
            {
                using var anonymous = await host.SendAsync(HttpMethod.Put, route.Path, """{"access":{"userIds":[],"groupIds":[]}}""");
                await AssertErrorAsync(host, anonymous, 401, "authentication_required");
            }
            await LoginAsync(host, user);
            foreach (var route in resources.Routes)
            {
                using var rejected = await host.SendAsync(HttpMethod.Put, route.Path, """{"access":{"userIds":[],"groupIds":[]}}""", csrf: user.Role != "admin");
                await AssertErrorAsync(host, rejected, user.Role == "admin" ? 400 : 403, user.Role == "admin" ? "invalid_csrf_token" : "access_denied");
            }
        }
        await using var check = fixture.Database.CreateContext();
        Assert.False(await check.AuditEvents.AnyAsync(entry => entry.Action.EndsWith(".access_replaced")));
        Assert.Single(await check.AgentVersions.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task InvalidAclPayloadsAndReferencesReturnSafeErrorsWithoutLosingOldAssignments()
    {
        await using var fixture = await Fixture.CreateAsync();
        var resources = await fixture.SeedResourcesAsync();
        await using var admin = await fixture.HostAsync();
        await LoginAsync(admin, fixture.Admin);
        await GrantAllAsync(admin, resources, fixture.Target.Id);
        admin.RequestId = "acl-invalid";
        foreach (var route in resources.Routes)
        {
            using var missing = await admin.SendAsync(HttpMethod.Put, route.Template.Replace("{" + route.Parameter + "}", Guid.NewGuid().ToString()),
                """{"access":{"userIds":[],"groupIds":[]}}""");
            await AssertErrorAsync(admin, missing, 404, "not_found");
            foreach (var body in new[]
            {
                "{}", """{"access":null}""", """{"access":{"userIds":null,"groupIds":[]}}""",
                """{"access":{"userIds":[],"groupIds":null}}""",
                """{"access":{"userIds":["00000000-0000-0000-0000-000000000000"],"groupIds":[]}}""",
                """{"access":{"userIds":[],"groupIds":["not-a-guid"]}}"""
            })
            {
                using var invalid = await admin.SendAsync(HttpMethod.Put, route.Path, body);
                await AssertErrorAsync(admin, invalid, 400, "validation_failed");
            }
            foreach (var body in new[]
            {
                JsonSerializer.Serialize(new { access = new { userIds = new[] { Guid.NewGuid() }, groupIds = Array.Empty<Guid>() } }),
                JsonSerializer.Serialize(new { access = new { userIds = Array.Empty<Guid>(), groupIds = new[] { Guid.NewGuid() } } })
            })
            {
                using var conflict = await admin.SendAsync(HttpMethod.Put, route.Path, body);
                await AssertErrorAsync(admin, conflict, 409, "conflict");
                Assert.DoesNotContain("23503", await conflict.Content.ReadAsStringAsync());
            }
        }
        await AssertOldGrantsAsync(fixture, resources);
    }

    [PostgreSqlFact]
    public async Task AclHttpAuditFailureRollsBackEveryResourceAndReturnsNoProviderDetails()
    {
        await using var fixture = await Fixture.CreateAsync();
        var resources = await fixture.SeedResourcesAsync();
        await using var admin = await fixture.HostAsync();
        await LoginAsync(admin, fixture.Admin);
        await GrantAllAsync(admin, resources, fixture.Target.Id);
        await using (var context = fixture.Database.CreateContext())
            await context.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_http_acl_audit() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'PRIVATE_PROVIDER_FAILURE'; END $$;
                CREATE TRIGGER reject_http_acl_audit BEFORE INSERT ON audit_events
                FOR EACH ROW EXECUTE FUNCTION reject_http_acl_audit();
                """);
        admin.RequestId = "acl-invalid";
        foreach (var route in resources.Routes)
        {
            using var failed = await admin.SendAsync(HttpMethod.Put, route.Path, """{"access":{"userIds":[],"groupIds":[]}}""");
            await AssertErrorAsync(admin, failed, 500, "internal_error");
            Assert.DoesNotContain("PRIVATE_PROVIDER_FAILURE", await failed.Content.ReadAsStringAsync());
        }
        await AssertOldGrantsAsync(fixture, resources);
    }

    [PostgreSqlFact]
    public async Task ConditionalAclWritesRejectStaleClientsAndRetriesDoNotInvalidateState()
    {
        await using var fixture = await Fixture.CreateAsync();
        var resources = await fixture.SeedResourcesAsync();
        await using var admin = await fixture.HostAsync();
        await LoginAsync(admin, fixture.Admin);
        var empty = new { userIds = Array.Empty<Guid>(), groupIds = Array.Empty<Guid>() };
        var desired = new { userIds = new[] { fixture.Target.Id }, groupIds = new[] { fixture.Group.Id } };
        foreach (var route in resources.Routes)
        {
            using var changed = await admin.SendAsync(HttpMethod.Put, route.Path,
                JsonSerializer.Serialize(new { access = desired, expectedAccess = empty }));
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            using var retry = await admin.SendAsync(HttpMethod.Put, route.Path,
                JsonSerializer.Serialize(new { access = desired, expectedAccess = empty }));
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            using var stale = await admin.SendAsync(HttpMethod.Put, route.Path,
                JsonSerializer.Serialize(new { access = empty, expectedAccess = empty }));
            await AssertErrorAsync(admin, stale, 409, "conflict");
            foreach (var expected in new[]
            {
                """{"userIds":null,"groupIds":[]}""",
                """{"userIds":[],"groupIds":["00000000-0000-0000-0000-000000000000"]}"""
            })
            {
                using var invalid = await admin.SendAsync(HttpMethod.Put, route.Path,
                    "{\"access\":" + JsonSerializer.Serialize(empty) + ",\"expectedAccess\":" + expected + "}");
                await AssertErrorAsync(admin, invalid, 400, "validation_failed");
            }
            // Sets, rather than ordering or duplicate entries, determine the expected state.
            using var clear = await admin.SendAsync(HttpMethod.Put, route.Path,
                JsonSerializer.Serialize(new { access = empty, expectedAccess = new { userIds = new[] { fixture.Target.Id, fixture.Target.Id }, groupIds = new[] { fixture.Group.Id } } }));
            Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        }
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(8, await check.AuditEvents.CountAsync(entry => entry.Action.EndsWith(".access_replaced")));
        Assert.Equal(3, await check.AgentVersions.CountAsync());
        Assert.Equal(3, (await check.KnowledgeSources.SingleAsync()).ChangeVersion);
        Assert.Equal(3, (await check.Documents.SingleAsync()).AccessVersion);
    }

    [PostgreSqlFact]
    public async Task ConcurrentAclChangesWithCommonExpectedStateHaveExactlyOneWinner()
    {
        await using var fixture = await Fixture.CreateAsync();
        var resources = await fixture.SeedResourcesAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        foreach (var route in resources.Routes)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<bool> ChangeAsync(Guid user)
            {
                await using var context = fixture.Database.CreateContext();
                await gate.Task.WaitAsync(deadline.Token);
                try
                {
                    await ReplaceAsync(context, user);
                    return true;
                }
                catch (AccessStateConflictException) { return false; }
            }
            async Task ReplaceAsync(ChatDbContext context, Guid user)
            {
                var expected = new AccessAssignmentState([], []);
                switch (route.Kind)
                {
                    case "agent": await new EfAgentConfigurationStore(context).ReplaceAccessAsync(fixture.Admin.Id, route.Id, [user], [], "race-acl", deadline.Token, expected); break;
                    case "source": await new EfKnowledgeSourceStore(context).ReplaceAccessAsync(fixture.Admin.Id, route.Id, [user], [], "race-acl", deadline.Token, expected); break;
                    case "document": await new EfDocumentCatalogStore(context).ReplaceAccessAsync(fixture.Admin.Id, route.Id, [user], [], "race-acl", deadline.Token, expected); break;
                    case "audit": await new EfAuditStore(context).ReplaceAccessAsync(fixture.Admin.Id, route.Id, [user], [], "race-acl", deadline.Token, expected); break;
                }
            }
            var first = ChangeAsync(fixture.Admin.Id);
            var second = ChangeAsync(fixture.Target.Id);
            gate.SetResult();
            var results = await Task.WhenAll(first, second);
            Assert.Single(results, success => success);
            Assert.Single(results, success => !success);
            await using var retry = fixture.Database.CreateContext();
            await ReplaceAsync(retry, results[0] ? fixture.Admin.Id : fixture.Target.Id);
        }
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(4, await check.AuditEvents.CountAsync(entry => entry.RequestId == "race-acl"));
        Assert.Equal(2, await check.AgentVersions.CountAsync());
        Assert.Equal(2, (await check.KnowledgeSources.SingleAsync()).ChangeVersion);
        Assert.Equal(2, (await check.Documents.SingleAsync()).AccessVersion);
    }

    [PostgreSqlFact]
    public async Task ConditionalRoleAndMembershipWritesPreserveSessionsAndAuditOnConflictOrRetry()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var admin = await fixture.HostAsync();
        await LoginAsync(admin, fixture.Admin);
        var rolePath = $"/api/admin/users/{fixture.Target.Id}/role";
        using var changed = await admin.SendAsync(HttpMethod.Put, rolePath, """{"roleId":"knowledge_admin","expectedRoleId":"user"}""");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        await using var target = await fixture.HostAsync();
        await LoginAsync(target, fixture.Target);
        using var retry = await admin.SendAsync(HttpMethod.Put, rolePath, """{"roleId":"knowledge_admin","expectedRoleId":"user"}""");
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        using var stale = await admin.SendAsync(HttpMethod.Put, rolePath, """{"roleId":"admin","expectedRoleId":"user"}""");
        await AssertErrorAsync(admin, stale, 409, "conflict");
        foreach (var expectedRole in new[] { "unknown", "" })
        {
            using var invalidRole = await admin.SendAsync(HttpMethod.Put, rolePath,
                JsonSerializer.Serialize(new { roleId = "user", expectedRoleId = expectedRole }));
            await AssertErrorAsync(admin, invalidRole, 400, "validation_failed");
        }
        using var stillLoggedIn = await target.SendAsync(HttpMethod.Get, "/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, stillLoggedIn.StatusCode);
        using var bypass = await target.SendAsync(HttpMethod.Put, rolePath, """{"roleId":"admin","expectedRoleId":"knowledge_admin"}""");
        await AssertErrorAsync(target, bypass, 403, "access_denied");
        var membersPath = $"/api/admin/groups/{fixture.Group.Id}/members";
        var memberChange = JsonSerializer.Serialize(new { userIds = new[] { fixture.Target.Id }, expectedUserIds = Array.Empty<Guid>() });
        using var membersChanged = await admin.SendAsync(HttpMethod.Put, membersPath, memberChange);
        Assert.Equal(HttpStatusCode.OK, membersChanged.StatusCode);
        using var membersRetry = await admin.SendAsync(HttpMethod.Put, membersPath, memberChange);
        Assert.Equal(HttpStatusCode.OK, membersRetry.StatusCode);
        using var membersStale = await admin.SendAsync(HttpMethod.Put, membersPath, """{"userIds":[],"expectedUserIds":[]}""");
        await AssertErrorAsync(admin, membersStale, 409, "conflict");
        using var invalidMembers = await admin.SendAsync(HttpMethod.Put, membersPath, """{"userIds":[],"expectedUserIds":["00000000-0000-0000-0000-000000000000"]}""");
        await AssertErrorAsync(admin, invalidMembers, 400, "validation_failed");
        await using var check = fixture.Database.CreateContext();
        Assert.Equal("knowledge_admin", (await check.Users.SingleAsync(user => user.Id == fixture.Target.Id)).Role);
        Assert.True(await check.AuthSessions.AnyAsync(session => session.UserId == fixture.Target.Id));
        Assert.Equal(fixture.Target.Id, (await check.GroupMemberships.SingleAsync()).UserId);
        Assert.Equal(2, await check.AuditEvents.CountAsync(entry => entry.Action == "user.role_changed" || entry.Action == "group.members_replaced"));
    }

    [PostgreSqlFact]
    public async Task ConcurrentRoleAndMembershipChangesCheckExpectedStateUnderWriteLock()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        foreach (var operation in new[] { "role", "members" })
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<bool> ChangeAsync(bool first)
            {
                await using var context = fixture.Database.CreateContext();
                await gate.Task.WaitAsync(deadline.Token);
                try
                {
                    if (operation == "role")
                        await new EfUserRoleStore(context).ChangeRoleAsync(fixture.Admin.Id, fixture.Target.Id,
                            first ? "auditor" : "department_head", "race-role", deadline.Token, "user");
                    else
                        await new EfGroupMembershipStore(context).ReplaceMembersAsync(fixture.Admin.Id, fixture.Group.Id,
                            [first ? fixture.Admin.Id : fixture.Target.Id], "race-members", deadline.Token, []);
                    return true;
                }
                catch (AccessStateConflictException) { return false; }
            }
            var first = ChangeAsync(true);
            var second = ChangeAsync(false);
            gate.SetResult();
            var results = await Task.WhenAll(first, second);
            Assert.Single(results, success => success);
            Assert.Single(results, success => !success);
            await using var retry = fixture.Database.CreateContext();
            if (operation == "role")
                Assert.Equal(doc_reader.Application.Models.ChangeUserRoleResult.Unchanged,
                    await new EfUserRoleStore(retry).ChangeRoleAsync(fixture.Admin.Id, fixture.Target.Id,
                        results[0] ? "auditor" : "department_head", "race-role", deadline.Token, "user"));
            else
                await new EfGroupMembershipStore(retry).ReplaceMembersAsync(fixture.Admin.Id, fixture.Group.Id,
                    [results[0] ? fixture.Admin.Id : fixture.Target.Id], "race-members", deadline.Token, []);
        }
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(2, await check.AuditEvents.CountAsync());
        Assert.Single(await check.GroupMemberships.ToArrayAsync());
    }

    private static async Task GrantAllAsync(Host host, Resources resources, Guid userId)
    {
        foreach (var route in resources.Routes)
        {
            using var granted = await host.SendAsync(HttpMethod.Put, route.Path,
                JsonSerializer.Serialize(new { access = new { userIds = new[] { userId }, groupIds = Array.Empty<Guid>() } }));
            Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
        }
    }

    private static async Task AssertOldGrantsAsync(Fixture fixture, Resources resources)
    {
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(fixture.Target.Id, (await check.AgentUserAccess.SingleAsync()).UserId);
        Assert.Equal(fixture.Target.Id, (await check.KnowledgeSourceUserAccess.SingleAsync()).UserId);
        Assert.Equal(fixture.Target.Id, (await check.DocumentUserAccess.SingleAsync()).UserId);
        Assert.Equal(fixture.Target.Id, (await check.AuditUserAccess.SingleAsync()).UserId);
        Assert.Equal(2, await check.AgentVersions.CountAsync());
        Assert.Equal(2, (await check.KnowledgeSources.SingleAsync()).ChangeVersion);
        Assert.Equal(2, (await check.Documents.SingleAsync()).AccessVersion);
        Assert.False(await check.AuditEvents.AnyAsync(entry => entry.RequestId == "acl-invalid"));
    }

    private sealed record AclRoute(string Kind, string Template, string Parameter, Guid Id)
    {
        public string Path => Template.Replace("{" + Parameter + "}", Id.ToString());
    }

    private sealed record Resources(AgentVersion Agent, KnowledgeSource Source, Document Document, AuditEvent Event)
    {
        public AclRoute[] Routes =>
        [
            new("agent", "/api/admin/agents/{agentId}/access", "agentId", Agent.AgentId),
            new("source", "/api/admin/knowledge-sources/{sourceId}/access", "sourceId", Source.Id),
            new("document", "/api/admin/documents/{documentId}/access", "documentId", Document.Id),
            new("audit", "/api/admin/audit-events/{eventId}/access", "eventId", Event.Id)
        ];
    }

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
            var audit = await context.AuditEvents.SingleAsync(entry => entry.Action == "user.role_changed");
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
        Assert.All(await context.AuditEvents.ToArrayAsync(), entry => Assert.Equal("authentication.login_succeeded", entry.Action));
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
        public async Task<Resources> SeedResourcesAsync()
        {
            await using var context = Database.CreateContext();
            var source = await new KnowledgeSourceService(new EfKnowledgeSourceStore(context)).SaveAsync(Admin.Id, null, "HTTP source", "", true, [], [], "acl-seed-source", default);
            var agent = await new AgentConfigurationService(new EfAgentConfigurationStore(context)).SaveAsync(Admin.Id, null,
                PostgresAgentConfigurationTests.Request([], [], [source.Id]), "acl-seed-agent", default);
            var document = new Document { OwnerId = Admin.Id, RelativePath = "http-acl.txt", ContentHash = new string('a', 64) };
            var audit = new AuditEvent { ActorUserId = Admin.Id, Action = "http.seed", EntityId = document.Id.ToString() };
            context.Documents.Add(document);
            context.AuditEvents.Add(audit);
            await context.SaveChangesAsync();
            return new(agent, source, document, audit);
        }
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
            services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
            services.AddScoped<IKnowledgeSourceStore, EfKnowledgeSourceStore>(); services.AddScoped<IAuditStore, EfAuditStore>();
            services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
            services.AddSingleton(new ApiFixtureOptions(true)); // Real commands must work even with fixture mode enabled.
        });
        private static AppUser User(string role) => new() { Username = "http-" + role, NormalizedUsername = ("http-" + role).ToUpperInvariant(), Role = role };
        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}
