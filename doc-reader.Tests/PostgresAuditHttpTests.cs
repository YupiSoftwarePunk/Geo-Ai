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
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.DataProtection;
using doc_reader.Infrastructure.Hosting;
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
        AuditEvent Event(Guid user, string action, int minutes) => new()
        {
            ActorUserId = user,
            EntityType = "user",
            EntityId = "fixture",
            Action = action,
            OccurredAtUtc = timestamp.AddMinutes(minutes),
            RequestId = "audit-filter-fixture"
        };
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
        var filter = new AuditEventFilter
        {
            Category = "access",
            ActorUserId = actor.Id,
            FromUtc = new DateTimeOffset(timestamp),
            ToUtc = new DateTimeOffset(timestamp.AddMinutes(10))
        };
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

    [PostgreSqlFact]
    public async Task RetriedFailureEventIsIdempotentAndPreservesOriginalTime()
    {
        await using var isolated = await Database.CreateAsync();
        var root = Path.Combine(Path.GetTempPath(), "audit-pg-outbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var keys = Path.Combine(root, "keys"); var spool = Path.Combine(root, "spool"); Directory.CreateDirectory(keys);
            var entry = new AuditFailureEntry(Guid.NewGuid(), null, "stable-request", DateTime.UtcNow);
            using (var first = new AuditFailureBuffer(spool, DataProtectionProvider.Create(new DirectoryInfo(keys))))
            {
                Assert.True(first.TryEnqueue(entry));
                await using var db = isolated.CreateContext(); await db.Database.MigrateAsync();
                await new EfAuditFailureWriter(db).WriteEventAsync(entry, default);
                // Simulate termination after the DB commit but before acknowledging the local record.
            }
            using (var reopened = new AuditFailureBuffer(spool, DataProtectionProvider.Create(new DirectoryInfo(keys))))
            {
                var pending = reopened.Peek(); Assert.Equal(entry, pending);
                await using var db = isolated.CreateContext();
                await new EfAuditFailureWriter(db).WriteEventAsync(pending!, default);
                reopened.Acknowledge(entry.Id);
                Assert.Equal(0, reopened.PendingCount);
            }
            await using var check = isolated.CreateContext();
            var stored = Assert.Single(await check.AuditEvents.Where(item => item.Id == entry.Id).ToArrayAsync());
            Assert.Equal(entry.RequestId, stored.RequestId);
            Assert.Equal(entry.OccurredAtUtc, stored.OccurredAtUtc, TimeSpan.FromMilliseconds(1));
            Assert.Null(stored.Changes);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [PostgreSqlFact]
    public async Task HttpFailureWritesCorrelatedEventWithoutLeakingDialogOrSecretsToProviders()
    {
        await using var isolated = await Database.CreateAsync();
        var user = new AppUser { Username = "audit-failure", NormalizedUsername = "AUDIT-FAILURE", Role = "admin" };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "AUDIT_LOGIN_SECRET");
        await using (var db = isolated.CreateContext()) { await db.Database.MigrateAsync(); db.Users.Add(user); await db.SaveChangesAsync(); }
        using var logs = new AuditLogCapture();
        await using var host = await Host.StartAsync(logProvider: logs, configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IAuditFailureWriter, EfAuditFailureWriter>();
        });
        using (var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"audit-failure","password":"AUDIT_LOGIN_SECRET"}"""))
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        host.RequestId = "audit-failure-request";
        var started = DateTime.UtcNow;
        using (var response = await host.SendAsync(HttpMethod.Get, "/tests/throw?prompt=FULL_DIALOG_SECRET&token=BEARER_TOKEN_SECRET"))
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        await using var database = isolated.CreateContext();
        var entry = await database.AuditEvents.SingleAsync(item => item.Action == "system.error");
        Assert.Equal(user.Id, entry.ActorUserId); Assert.Equal("audit-failure-request", entry.RequestId);
        Assert.InRange(entry.OccurredAtUtc, started.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
        Assert.Null(entry.Changes);
        var captured = string.Join("\n", logs.Messages);
        Assert.DoesNotContain("AUDIT_LOGIN_SECRET", captured);
        Assert.DoesNotContain("FULL_DIALOG_SECRET", captured);
        Assert.DoesNotContain("BEARER_TOKEN_SECRET", captured);
        Assert.DoesNotContain("SYNTHETIC_SECRET", captured);
    }

    private sealed class AuditLogCapture : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) { Messages.Enqueue(categoryName); return this; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull { Messages.Enqueue(state.ToString()!); return null; }
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        { Messages.Enqueue(formatter(state, exception) + exception); }
        public void Dispose() { }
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
