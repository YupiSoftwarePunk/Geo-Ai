using System.Net;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresAuthenticationAuditTests
{
    private const string Password = "AUDIT_PASSWORD_SENTINEL_123";

    [PostgreSqlFact]
    public async Task OutcomesAndLogoutArePersistedWithoutCredentials()
    {
        await using var database = await Database.CreateAsync();
        var user = await SeedAsync(database);
        var current = new CurrentUser(user.Id);
        var clock = new Clock();
        await using var context = database.CreateContext();
        var service = Service(context, current, clock);
        Assert.Null(await service.LoginAsync("missing", Password, default, "audit-unknown"));
        Assert.Null(await service.LoginAsync("review", "incorrect-password", default, "audit-wrong"));
        Assert.Null(await service.LoginAsync("review", "incorrect-password", default, "audit-lock"));
        Assert.Null(await service.LoginAsync("review", Password, default, "audit-blocked"));
        clock.Now = clock.Now.AddSeconds(31);
        var login = (await service.LoginAsync("review", Password, default, "audit-success"))!;
        current.SessionId = login.SessionId;
        await service.LogoutAsync(default, "audit-logout");
        await service.LogoutAsync(default, "audit-repeat");
        await using var check = database.CreateContext();
        var entries = await check.AuditEvents.ToArrayAsync();
        Assert.Equal(7, entries.Length);
        Assert.Equal(4, entries.Count(entry => entry.Action == "authentication.login_failed"));
        Assert.Single(entries, entry => entry.Action == "authentication.account_locked");
        Assert.Single(entries, entry => entry.Action == "authentication.login_succeeded");
        Assert.Single(entries, entry => entry.Action == "authentication.logout");
        Assert.All(entries, entry => { Assert.Equal("authentication", entry.EntityType); Assert.Null(entry.Changes); Assert.NotNull(entry.RequestId); });
        Assert.All(entries.Where(entry => entry.Action == "authentication.login_failed"), entry => Assert.Null(entry.ActorUserId));
        Assert.Equal("unknown", entries.Single(entry => entry.RequestId == "audit-unknown").EntityId);
        Assert.Empty(await check.AuthSessions.ToArrayAsync());
        var journal = JsonSerializer.Serialize(entries);
        foreach (var secret in new[] { Password, "incorrect-password", user.PasswordHash, login.SessionId.ToString() })
            Assert.DoesNotContain(secret, journal);
    }

    [PostgreSqlFact]
    public async Task AuditFailureRollsBackFailedAttemptAndSuccessfulSession()
    {
        await using var database = await Database.CreateAsync();
        await SeedAsync(database);
        await RejectAuditAsync(database);
        foreach (var password in new[] { "incorrect-password", Password })
        {
            await using var context = database.CreateContext();
            await Assert.ThrowsAsync<DbUpdateException>(() => Service(context).LoginAsync("review", password, default, "audit-failure"));
            await using var check = database.CreateContext();
            Assert.Equal(0, (await check.Users.SingleAsync()).FailedLoginAttempts);
            Assert.Null((await check.Users.SingleAsync()).LockoutEndUtc);
            Assert.Empty(await check.AuthSessions.ToArrayAsync());
            Assert.Empty(await check.AuditEvents.ToArrayAsync());
        }
    }

    [PostgreSqlFact]
    public async Task LogoutAuditFailurePreservesSessionForRetry()
    {
        await using var database = await Database.CreateAsync();
        var user = await SeedAsync(database);
        var session = new AuthSession { UserId = user.Id, ExpiresAtUtc = DateTime.UtcNow.AddHours(1) };
        await using (var seed = database.CreateContext()) { seed.AuthSessions.Add(session); await seed.SaveChangesAsync(); }
        await RejectAuditAsync(database);
        await using var context = database.CreateContext();
        await Assert.ThrowsAsync<DbUpdateException>(() => new EfAccountStore(context).RevokeSessionAsync(session.Id, default, "logout-failure"));
        await using var check = database.CreateContext();
        Assert.Equal(session.Id, (await check.AuthSessions.SingleAsync()).Id);
        Assert.Empty(await check.AuditEvents.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task RealHttpLoginLogoutAndOldCookieReplayUsePersistentSessionAndAudit()
    {
        await using var database = await Database.CreateAsync();
        await SeedAsync(database);
        await using var host = await ApiErrorHttpTests.TestHost.StartAsync(requireHttps: true, configureServices: services =>
        {
            services.AddScoped(_ => database.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
        });
        host.RequestId = "http-login-audit";
        using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = "review", password = Password }));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = login.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("doc-reader.session=")).Split(';')[0];
        host.RequestId = "http-logout-audit";
        using var logout = await host.SendAsync(HttpMethod.Post, "/api/auth/logout");
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var replay = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        replay.Headers.Add("Cookie", cookie);
        using var response = await host.Client.SendAsync(replay);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await using var check = database.CreateContext();
        Assert.Empty(await check.AuthSessions.ToArrayAsync());
        Assert.Equal(new[] { "authentication.login_succeeded", "authentication.logout" },
            await check.AuditEvents.OrderBy(entry => entry.OccurredAtUtc).Select(entry => entry.Action).ToArrayAsync());
    }

    private static async Task<AppUser> SeedAsync(Database database)
    {
        await using var context = database.CreateContext();
        await context.Database.MigrateAsync();
        var user = new AppUser { Username = "review", NormalizedUsername = "REVIEW", Role = "user" };
        user.PasswordHash = new UserPasswordHasher().Hash(user, Password);
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }
    private static AccountService Service(ChatDbContext context, ICurrentUser? current = null, TimeProvider? clock = null) =>
        new(new EfAccountStore(context), null!, new UserPasswordHasher(), current!, PaginationOptions.Default, null!,
            SessionLifetimeOptions.Default, clock ?? TimeProvider.System, LoginProtectionOptions.Default with { MaxFailedAttempts = 2, LockoutDuration = TimeSpan.FromSeconds(30) });
    private static async Task RejectAuditAsync(Database database)
    {
        await using var context = database.CreateContext();
        await context.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_auth_audit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW."EntityType" = 'authentication' THEN RAISE EXCEPTION 'Synthetic audit failure'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER reject_auth_audit BEFORE INSERT ON audit_events FOR EACH ROW EXECUTE FUNCTION reject_auth_audit();
            """);
    }
    private sealed class CurrentUser(Guid id) : ICurrentUser
    {
        public Guid UserId => id;
        public Guid SessionId { get; set; }
    }
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
