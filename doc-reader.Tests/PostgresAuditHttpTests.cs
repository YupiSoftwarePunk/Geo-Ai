using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Models;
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
public sealed class PostgresAuditHttpTests
{
    [PostgreSqlFact]
    public async Task FiltersApplyOnlyToAssignedEventsBeforePagination()
    {
        await using var isolated = await Database.CreateAsync();
        var reader = new AppUser { Username = "filter-auditor", NormalizedUsername = "FILTER-AUDITOR", Role = "auditor", PasswordHash = "fixture" };
        reader.PasswordHash = new UserPasswordHasher().Hash(reader, "AUDIT_TEST_PASSWORD");
        var actor = new AppUser { Username = "filter-actor", NormalizedUsername = "FILTER-ACTOR", Role = "admin", PasswordHash = "fixture" };
        var other = new AppUser { Username = "filter-other", NormalizedUsername = "FILTER-OTHER", Role = "admin", PasswordHash = "fixture" };
        var timestamp = new DateTime(2026, 1, 5, 12, 0, 0, DateTimeKind.Utc);
        AuditEvent Event(Guid user, string action, int minutes) => new() { ActorUserId = user, EntityType = "user", EntityId = "fixture", Action = action,
            OccurredAtUtc = timestamp.AddMinutes(minutes), RequestId = "audit-filter-fixture" };
        var first = Event(actor.Id, "user.role_changed", 0); var second = Event(actor.Id, "group.members_replaced", 1);
        var differentActor = Event(other.Id, "user.role_changed", 2); var hidden = Event(actor.Id, "user.role_changed", 3);
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync(); db.Users.AddRange(reader, actor, other); db.AuditEvents.AddRange(first, second, differentActor, hidden);
            db.AuditUserAccess.AddRange(new[] { first, second, differentActor }.Select(entry => new AuditUserAccess { AuditEventId = entry.Id, UserId = reader.Id }));
            await db.SaveChangesAsync();
        }
        await using var check = isolated.CreateContext();
        var store = new EfAuditStore(check);
        var filter = new AuditEventFilter { Category = "access", ActorUserId = actor.Id,
            FromUtc = new DateTimeOffset(timestamp), ToUtc = new DateTimeOffset(timestamp.AddMinutes(10)) };
        Assert.Equal(second.Id, Assert.Single(await store.ReadAssignedFilteredAsync(reader.Id, 0, 1, filter, default)).Id);
        Assert.Equal(first.Id, Assert.Single(await store.ReadAssignedFilteredAsync(reader.Id, 1, 1, filter, default)).Id);
        Assert.Empty(await store.ReadAssignedFilteredAsync(reader.Id, 2, 1, filter, default));
        Assert.Throws<ArgumentException>(() => new AuditEventFilter { FromUtc = DateTimeOffset.UtcNow, ToUtc = DateTimeOffset.UtcNow.AddDays(-1) }.Validate());
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IAuditStore, EfAuditStore>();
        });
        using (var anonymous = await host.SendAsync(HttpMethod.Get, "/api/admin/audit-events?category=access")) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using (var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"filter-auditor","password":"AUDIT_TEST_PASSWORD"}""")) Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using (var response = await host.SendAsync(HttpMethod.Get, $"/api/admin/audit-events?category=access&actorUserId={actor.Id}&limit=1"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(second.Id, Assert.Single((await response.Content.ReadFromJsonAsync<AuditEventResponse[]>())!).Id);
            Assert.Equal("true", response.Headers.GetValues("X-Has-More").Single());
        }
        using (var invalid = await host.SendAsync(HttpMethod.Get, "/api/admin/audit-events?category=unknown")) Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [PostgreSqlFact]
    public async Task SystemFailureAuditPersistsOnlySafeMetadata()
    {
        await using var isolated = await Database.CreateAsync();
        await using var database = isolated.CreateContext();
        await database.Database.MigrateAsync();
        await new EfAuditFailureWriter(database).WriteAsync(null, "safe-request-id", default);
        var entry = await database.AuditEvents.SingleAsync(item => item.Action == "system.error");
        Assert.Null(entry.ActorUserId); Assert.Null(entry.Changes);
        Assert.Equal("safe-request-id", entry.RequestId); Assert.Equal("request", entry.EntityId);
    }

    [PostgreSqlFact] public Task WithoutFixtures() => Verify(false);
    [PostgreSqlFact] public Task WithFixtures() => Verify(true);
    private static async Task Verify(bool enabled)
    {
        await using var isolated = await Database.CreateAsync();
        var users = new[] { "admin", "auditor", "user", "department_head", "knowledge_admin" }.Select(role =>
        {
            var user = new AppUser { Username = role, NormalizedUsername = role.ToUpperInvariant(), Role = role };
            user.PasswordHash = new UserPasswordHasher().Hash(user, "AUDIT_TEST_PASSWORD"); return user;
        }).ToArray();
        var groups = new[] { new AppGroup { Name = "first" }, new AppGroup { Name = "second" } };
        var events = Enumerable.Range(0, 3).Select(i => new AuditEvent { ActorUserId = users[0].Id, Action = "test.event", EntityId = Guid.NewGuid().ToString(), Changes = "{\"private\":\"PRIVATE_SECRET\"}", OccurredAtUtc = DateTime.UtcNow.AddMinutes(i) }).ToArray();
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync(); db.Users.AddRange(users); db.Groups.AddRange(groups); db.AuditEvents.AddRange(events);
            foreach (var user in users) foreach (var group in groups) db.GroupMemberships.Add(new() { UserId = user.Id, GroupId = group.Id });
            foreach (var entry in events.Take(2)) foreach (var group in groups) db.AuditGroupAccess.Add(new() { AuditEventId = entry.Id, GroupId = group.Id });
            await db.SaveChangesAsync();
        }
        foreach (var user in users)
        {
            await using var host = await Host.StartAsync(configureServices: services =>
            {
                services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>(); services.AddScoped<IAuditStore, EfAuditStore>(); services.AddSingleton(new ApiFixtureOptions(enabled));
            });
            using var anonymous = await host.SendAsync(HttpMethod.Get, "/api/admin/audit-events"); Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = user.Username, password = "AUDIT_TEST_PASSWORD" })); Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            var allowed = user.Role is "admin" or "auditor";
            using var list = await host.SendAsync(HttpMethod.Get, "/api/admin/audit-events?limit=1"); Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, list.StatusCode);
            if (!allowed) { using var denied = await host.SendAsync(HttpMethod.Get, $"/api/admin/audit-events/{events[0].Id}"); Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode); continue; }
            Assert.False(list.Headers.Contains("X-API-Implementation")); Assert.Equal(events[1].Id, Assert.Single((await list.Content.ReadFromJsonAsync<AuditEventResponse[]>())!).Id); Assert.Equal("true", list.Headers.GetValues("X-Has-More").Single());
            using var page = await host.SendAsync(HttpMethod.Get, "/api/admin/audit-events?offset=1&limit=1"); Assert.Equal(events[0].Id, Assert.Single((await page.Content.ReadFromJsonAsync<AuditEventResponse[]>())!).Id);
            using var card = await host.SendAsync(HttpMethod.Get, $"/api/admin/audit-events/{events[0].Id}"); Assert.Equal(HttpStatusCode.OK, card.StatusCode); Assert.DoesNotContain("PRIVATE_SECRET", await card.Content.ReadAsStringAsync());
            foreach (var id in new[] { events[2].Id, Guid.NewGuid(), groups[0].Id })
            {
                using var hidden = await host.SendAsync(HttpMethod.Get, $"/api/admin/audit-events/{id}"); Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
                using var json = JsonDocument.Parse(await hidden.Content.ReadAsStringAsync()); Assert.Equal(hidden.Headers.GetValues("X-Request-ID").Single(), json.RootElement.GetProperty("requestId").GetString());
            }
            await using (var db = isolated.CreateContext()) await db.GroupMemberships.Where(m => m.UserId == user.Id && m.GroupId == groups[0].Id).ExecuteDeleteAsync();
            using var retained = await host.SendAsync(HttpMethod.Get, $"/api/admin/audit-events/{events[0].Id}"); Assert.Equal(HttpStatusCode.OK, retained.StatusCode);
            await using (var db = isolated.CreateContext()) await db.GroupMemberships.Where(m => m.UserId == user.Id).ExecuteDeleteAsync();
            using var revoked = await host.SendAsync(HttpMethod.Get, $"/api/admin/audit-events/{events[0].Id}"); Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
            await using (var db = isolated.CreateContext()) { db.AuditUserAccess.Add(new() { AuditEventId = events[0].Id, UserId = user.Id }); await db.SaveChangesAsync(); }
            using var direct = await host.SendAsync(HttpMethod.Get, $"/api/admin/audit-events/{events[0].Id}"); Assert.Equal(HttpStatusCode.OK, direct.StatusCode);
            await using (var db = isolated.CreateContext()) await db.AuditUserAccess.Where(a => a.UserId == user.Id).ExecuteDeleteAsync();
            using var empty = await host.SendAsync(HttpMethod.Get, "/api/admin/audit-events"); Assert.Empty((await empty.Content.ReadFromJsonAsync<AuditEventResponse[]>())!);
        }
    }
}
