using System.Data.Common;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresUserRoleTests
{
    [PostgreSqlFact]
    public async Task EveryRoleCanBeAssignedWithoutChangingAccountDataAndAllOldSessionsAreRevoked()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var database = fixture.Database.CreateContext();
        var group = new AppGroup { Name = "department" };
        var chat = new Chat { UserId = fixture.Target.Id, Title = "PRIVATE_CHAT" };
        database.Groups.Add(group);
        database.GroupMemberships.Add(new GroupMembership { GroupId = group.Id, UserId = fixture.Target.Id });
        database.Chats.Add(chat);
        await database.SaveChangesAsync();
        foreach (var role in new[] { SystemRoles.DepartmentHead, SystemRoles.KnowledgeAdmin, SystemRoles.SystemAdmin, SystemRoles.Auditor, SystemRoles.User })
        {
            database.AuthSessions.AddRange(new AuthSession { UserId = fixture.Target.Id, ExpiresAtUtc = DateTime.UtcNow.AddHours(1) },
                new AuthSession { UserId = fixture.Target.Id, ExpiresAtUtc = DateTime.UtcNow.AddDays(-1) });
            await database.SaveChangesAsync();
            Assert.Equal(ChangeUserRoleResult.Changed, await fixture.ChangeAsync(fixture.Admin.Id, fixture.Target.Id, role));
            var user = await database.Users.AsNoTracking().SingleAsync(item => item.Id == fixture.Target.Id);
            Assert.Equal(role, user.Role);
            Assert.Equal("PRIVATE_PASSWORD_HASH", user.PasswordHash);
            Assert.Equal(fixture.Target.Username, user.Username);
            Assert.Equal(fixture.Target.CreatedAtUtc, user.CreatedAtUtc, TimeSpan.FromMilliseconds(1));
            Assert.Empty(await database.AuthSessions.Where(session => session.UserId == user.Id).ToArrayAsync());
            Assert.True(await database.AuthSessions.AnyAsync(session => session.Id == fixture.AdminSession.Id));
        }
        Assert.Single(await database.GroupMemberships.ToArrayAsync());
        Assert.Equal("PRIVATE_CHAT", (await database.Chats.SingleAsync()).Title);
        var audits = await database.AuditEvents.ToArrayAsync();
        Assert.Equal(5, audits.Length);
        Assert.All(audits, entry =>
        {
            Assert.Equal(fixture.Admin.Id, entry.ActorUserId);
            Assert.Equal("user.role_changed", entry.Action);
            Assert.Equal("user", entry.EntityType);
            Assert.Equal(fixture.Target.Id.ToString(), entry.EntityId);
            Assert.Equal("role-test", entry.RequestId);
            Assert.DoesNotContain("PRIVATE", entry.Changes!);
            using var changes = JsonDocument.Parse(entry.Changes!);
            Assert.Equal(2, changes.RootElement.GetProperty("RevokedSessions").GetInt32());
            Assert.True(SystemRoles.IsKnown(changes.RootElement.GetProperty("OldRole").GetString()));
            Assert.True(SystemRoles.IsKnown(changes.RootElement.GetProperty("Role").GetString()));
        });
    }

    [PostgreSqlFact]
    public async Task OtherRolesMissingActorAndStaleTrackedAdministratorCannotChangeRoles()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var context = fixture.Database.CreateContext();
        foreach (var role in SystemRoles.All.Where(role => role != SystemRoles.SystemAdmin))
        {
            await context.Users.Where(user => user.Id == fixture.Target.Id).ExecuteUpdateAsync(setters => setters.SetProperty(user => user.Role, role));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.ChangeAsync(fixture.Target.Id, fixture.Target.Id, "admin"));
        }
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.ChangeAsync(Guid.NewGuid(), fixture.Target.Id, "admin"));
        await context.Users.SingleAsync(user => user.Id == fixture.Admin.Id);
        await using (var other = fixture.Database.CreateContext())
            await other.Users.Where(user => user.Id == fixture.Admin.Id).ExecuteUpdateAsync(setters => setters.SetProperty(user => user.Role, "user"));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfUserRoleStore(context)
            .ChangeRoleAsync(fixture.Admin.Id, fixture.Target.Id, "admin", "stale", default));
        Assert.Empty(await context.AuditEvents.ToArrayAsync());
        Assert.Single(await context.AuthSessions.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task MissingUserNoOpAndLastAdministratorLeaveSessionsAndAuditUnchanged()
    {
        await using var fixture = await Fixture.CreateAsync();
        Assert.Equal(ChangeUserRoleResult.NotFound, await fixture.ChangeAsync(fixture.Admin.Id, Guid.NewGuid(), "user"));
        Assert.Equal(ChangeUserRoleResult.Unchanged, await fixture.ChangeAsync(fixture.Admin.Id, fixture.Admin.Id, "admin"));
        Assert.Equal(ChangeUserRoleResult.LastAdministrator, await fixture.ChangeAsync(fixture.Admin.Id, fixture.Admin.Id, "user"));
        await using var context = fixture.Database.CreateContext();
        Assert.Equal("admin", (await context.Users.SingleAsync(user => user.Id == fixture.Admin.Id)).Role);
        Assert.Single(await context.AuthSessions.ToArrayAsync());
        Assert.Empty(await context.AuditEvents.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task SelfDemotionIsAllowedWithAnotherAdministratorAndOldSessionNeverReturns()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.ChangeAsync(fixture.Admin.Id, fixture.Target.Id, "admin");
        Assert.Equal(ChangeUserRoleResult.Changed, await fixture.ChangeAsync(fixture.Admin.Id, fixture.Admin.Id, "user"));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.ChangeAsync(fixture.Admin.Id, fixture.Admin.Id, "admin"));
        await fixture.ChangeAsync(fixture.Target.Id, fixture.Admin.Id, "admin");
        await using var context = fixture.Database.CreateContext();
        var accounts = new EfAccountStore(context);
        Assert.False(await accounts.IsSessionValidAsync(fixture.Admin.Id, fixture.AdminSession.Id, DateTime.UtcNow, default));
        var session = new AuthSession { UserId = fixture.Admin.Id, ExpiresAtUtc = DateTime.UtcNow.AddHours(1) };
        Assert.True(await accounts.TryCreateSessionAsync(session, "admin", default));
        Assert.True(await accounts.IsSessionValidAsync(fixture.Admin.Id, session.Id, DateTime.UtcNow, default));
    }

    [PostgreSqlFact]
    public async Task AuditFailureRollsBackRoleAndSessionRevocation()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var context = fixture.Database.CreateContext();
        var session = new AuthSession { UserId = fixture.Target.Id, ExpiresAtUtc = DateTime.UtcNow.AddHours(1) };
        context.AuthSessions.Add(session);
        await context.SaveChangesAsync();
        await context.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_role_audit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW."Action" = 'user.role_changed' THEN RAISE EXCEPTION 'test audit failure'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER reject_role_audit BEFORE INSERT ON audit_events
            FOR EACH ROW EXECUTE FUNCTION reject_role_audit();
            """);
        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.ChangeAsync(fixture.Admin.Id, fixture.Target.Id, "admin"));
        Assert.Equal("user", (await context.Users.AsNoTracking().SingleAsync(user => user.Id == fixture.Target.Id)).Role);
        Assert.True(await new EfAccountStore(context).IsSessionValidAsync(fixture.Target.Id, session.Id, DateTime.UtcNow, default));
        Assert.Empty(await context.AuditEvents.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task ConcurrentSelfDemotionsCannotRemoveBothAdministrators()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.ChangeAsync(fixture.Admin.Id, fixture.Target.Id, "admin");
        var results = await Task.WhenAll(fixture.ChangeAsync(fixture.Admin.Id, fixture.Admin.Id, "user"),
            fixture.ChangeAsync(fixture.Target.Id, fixture.Target.Id, "user"));
        Assert.Contains(ChangeUserRoleResult.Changed, results);
        Assert.Contains(ChangeUserRoleResult.LastAdministrator, results);
        await using var context = fixture.Database.CreateContext();
        Assert.Equal(1, await context.Users.CountAsync(user => user.Role == "admin"));
        Assert.Equal(2, await context.AuditEvents.CountAsync());
    }

    [PostgreSqlFact]
    public async Task ConcurrentDeletionAndDemotionUseTheSameLastAdministratorGuard()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.ChangeAsync(fixture.Admin.Id, fixture.Target.Id, "admin");
        async Task<DeleteAccountResult?> DeleteAsync()
        {
            await using var context = fixture.Database.CreateContext();
            // Deletion uses only the account store and current user; other dependencies are unused.
            var accounts = new AccountService(new EfAccountStore(context), null!, null!, new CurrentUser(fixture.Admin.Id), null!, null!, doc_reader.Application.Options.SessionLifetimeOptions.Default, TimeProvider.System, doc_reader.Application.Options.LoginProtectionOptions.Default);
            try { return await accounts.DeleteAsync(fixture.Target.Id, "account-delete", default); }
            catch (ResourceAccessDeniedException) { return null; }
        }
        var deletion = DeleteAsync();
        var demotion = fixture.ChangeAsync(fixture.Admin.Id, fixture.Admin.Id, "user");
        await Task.WhenAll(deletion, demotion);
        Assert.True((await deletion == DeleteAccountResult.Deleted && await demotion == ChangeUserRoleResult.LastAdministrator) ||
            (await deletion is null && await demotion == ChangeUserRoleResult.Changed));
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(1, await check.Users.CountAsync(user => user.Role == "admin"));
    }

    [PostgreSqlFact]
    public async Task LoginStartedBeforeRoleChangeIsCommittedThenRevoked()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pause = new PauseLogin();
        await using var loginContext = new ChatDbContext(new DbContextOptionsBuilder<ChatDbContext>()
            .UseNpgsql(fixture.Database.ConnectionString).AddInterceptors(pause).Options);
        var session = new AuthSession { UserId = fixture.Target.Id, ExpiresAtUtc = DateTime.UtcNow.AddHours(1) };
        var login = new EfAccountStore(loginContext).TryCreateSessionAsync(session, "user", deadline.Token);
        try
        {
            await pause.Locked.Task.WaitAsync(deadline.Token);
            var change = fixture.ChangeAsync(fixture.Admin.Id, fixture.Target.Id, "department_head", deadline.Token);
            pause.Resume.TrySetResult();
            Assert.True(await login);
            Assert.Equal(ChangeUserRoleResult.Changed, await change);
        }
        finally { pause.Resume.TrySetResult(); }
        await using var check = fixture.Database.CreateContext();
        Assert.False(await new EfAccountStore(check).IsSessionValidAsync(fixture.Target.Id, session.Id, DateTime.UtcNow, default));
    }

    [PostgreSqlFact]
    public async Task LoginUsingOldRoleWaitsForChangeAndCannotInsertAnOldSession()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pause = new PauseRoleSave();
        await using var roleContext = new ChatDbContext(new DbContextOptionsBuilder<ChatDbContext>()
            .UseNpgsql(fixture.Database.ConnectionString).AddInterceptors(pause).Options);
        var change = new EfUserRoleStore(roleContext).ChangeRoleAsync(fixture.Admin.Id, fixture.Target.Id, "department_head", "role-test", deadline.Token);
        await using var loginContext = fixture.Database.CreateContext();
        var session = new AuthSession { UserId = fixture.Target.Id, ExpiresAtUtc = DateTime.UtcNow.AddHours(1) };
        try
        {
            await pause.Changed.Task.WaitAsync(deadline.Token);
            var login = new EfAccountStore(loginContext).TryCreateSessionAsync(session, "user", deadline.Token);
            pause.Resume.TrySetResult();
            Assert.Equal(ChangeUserRoleResult.Changed, await change);
            Assert.False(await login);
        }
        finally { pause.Resume.TrySetResult(); }
        Assert.False(await loginContext.AuthSessions.AnyAsync(item => item.Id == session.Id));
    }

    private sealed class PauseLogin : DbCommandInterceptor
    {
        public TaskCompletionSource Locked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal))
            {
                Locked.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }

    private sealed class CurrentUser(Guid userId) : ICurrentUser
    {
        public Guid UserId => userId;
        public Guid SessionId => Guid.Empty;
    }

    private sealed class PauseRoleSave : SaveChangesInterceptor
    {
        public TaskCompletionSource Changed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Changed.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    private sealed class Fixture(Database database) : IAsyncDisposable
    {
        public Database Database { get; } = database;
        public AppUser Admin { get; } = User("actor", "admin");
        public AppUser Target { get; } = User("target", "user");
        public AuthSession AdminSession { get; private set; } = null!;
        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture(await Database.CreateAsync());
            try
            {
                await using var context = fixture.Database.CreateContext();
                await context.Database.MigrateAsync();
                fixture.AdminSession = new AuthSession { UserId = fixture.Admin.Id, ExpiresAtUtc = DateTime.UtcNow.AddHours(1) };
                context.Users.AddRange(fixture.Admin, fixture.Target);
                context.AuthSessions.Add(fixture.AdminSession);
                await context.SaveChangesAsync();
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }
        public async Task<ChangeUserRoleResult> ChangeAsync(Guid actor, Guid target, string role, CancellationToken token = default)
        {
            await using var context = Database.CreateContext();
            return await new UserRoleService(new EfUserRoleStore(context)).ChangeRoleAsync(actor, target, role, "role-test", token);
        }
        public ValueTask DisposeAsync() => Database.DisposeAsync();
        private static AppUser User(string name, string role) => new()
        { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role, PasswordHash = "PRIVATE_PASSWORD_HASH" };
    }
}
