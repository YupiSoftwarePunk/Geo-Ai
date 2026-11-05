using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresAccountAdministrationTests
{
    private const string Password = "ACCOUNT_PASSWORD_SENTINEL_123";

    [PostgreSqlFact]
    public async Task HttpCreationAndDeletionAuditActorTimeAndRequestWithoutCredentials()
    {
        await using var fixture = await Fixture.CreateAsync();
        var logs = new Logs();
        await using var admin = await fixture.HostAsync(logs);
        await LoginAsync(admin, fixture.Admin);
        admin.RequestId = "account-create";
        using var created = await admin.SendAsync(HttpMethod.Post, "/api/users", Body("created"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var user = (await created.Content.ReadFromJsonAsync<UserResponse>())!;
        using var duplicate = await admin.SendAsync(HttpMethod.Post, "/api/users", Body("CREATED"));
        await ErrorAsync(admin, duplicate, 409, "username_already_exists");
        await using var reader = await fixture.HostAsync(logs);
        await LoginAsync(reader, user);
        foreach (var role in new[] { "user", "department_head", "knowledge_admin", "auditor" })
        {
            await using var context = fixture.Database.CreateContext();
            await context.Users.Where(item => item.Id == fixture.Reader.Id).ExecuteUpdateAsync(set => set.SetProperty(item => item.Role, role));
            await using var denied = await fixture.HostAsync(logs);
            await LoginAsync(denied, fixture.Reader);
            using var createDenied = await denied.SendAsync(HttpMethod.Post, "/api/users", Body("forbidden"));
            await ErrorAsync(denied, createDenied, 403, "access_denied");
            using var deleteDenied = await denied.SendAsync(HttpMethod.Delete, $"/api/users/{user.Id}");
            await ErrorAsync(denied, deleteDenied, 403, "access_denied");
        }
        admin.RequestId = "account-delete";
        using var deleted = await admin.SendAsync(HttpMethod.Delete, $"/api/users/{user.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var repeated = await admin.SendAsync(HttpMethod.Delete, $"/api/users/{user.Id}");
        await ErrorAsync(admin, repeated, 404, "user_not_found");
        using var oldSession = await reader.SendAsync(HttpMethod.Get, "/api/auth/me");
        await ErrorAsync(reader, oldSession, 401, "authentication_required");
        await using var check = fixture.Database.CreateContext();
        var events = await check.AuditEvents.Where(entry => entry.Action == "user.created" || entry.Action == "user.deleted")
            .OrderBy(entry => entry.Action).ToArrayAsync();
        Assert.Equal(new[] { "user.created", "user.deleted" }, events.Select(entry => entry.Action));
        Assert.All(events, entry =>
        {
            Assert.Equal(fixture.Admin.Id, entry.ActorUserId);
            Assert.Equal(fixture.Clock.GetUtcNow().UtcDateTime, entry.OccurredAtUtc, TimeSpan.FromMilliseconds(1));
            Assert.Equal(user.Id.ToString(), entry.EntityId);
            Assert.Equal("user", entry.EntityType);
            var changes = JsonNode.Parse(entry.Changes!)!.AsObject();
            Assert.Single(changes);
            Assert.Equal("user", changes["Role"]!.GetValue<string>());
        });
        Assert.Equal("account-create", events[0].RequestId);
        Assert.Equal("account-delete", events[1].RequestId);
        Assert.False(await check.Users.AnyAsync(item => item.Id == user.Id));
        Assert.False(await check.AuthSessions.AnyAsync(session => session.UserId == user.Id));
        var captured = string.Join('\n', logs.Messages) + JsonSerializer.Serialize(events) + await created.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Password, captured);
        Assert.DoesNotContain(fixture.Admin.PasswordHash, captured);
        Assert.DoesNotContain(fixture.Reader.PasswordHash, captured);
        Assert.DoesNotContain("PasswordHash", captured);
    }

    [PostgreSqlFact]
    public async Task AuditFailureRollsBackAccountHistorySessionAndMembershipAndAllowsRetry()
    {
        await using var fixture = await Fixture.CreateAsync();
        var chat = new Chat { UserId = fixture.Reader.Id, Title = "keep history" };
        var group = new AppGroup { Name = "keep group" };
        await using (var seed = fixture.Database.CreateContext())
        {
            seed.Chats.Add(chat);
            seed.ChatMessages.Add(new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.User, Content = "keep message" });
            seed.Groups.Add(group);
            seed.GroupMemberships.Add(new GroupMembership { GroupId = group.Id, UserId = fixture.Reader.Id });
            await seed.SaveChangesAsync();
        }
        await using var admin = await fixture.HostAsync();
        await LoginAsync(admin, fixture.Admin);
        await using var reader = await fixture.HostAsync();
        await LoginAsync(reader, fixture.Reader);
        await using (var fail = fixture.Database.CreateContext())
            await fail.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_account_audit() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN IF NEW."Action" IN ('user.created', 'user.deleted') THEN RAISE EXCEPTION 'PRIVATE_ACCOUNT_AUDIT_FAILURE'; END IF; RETURN NEW; END $$;
                CREATE TRIGGER reject_account_audit BEFORE INSERT ON audit_events
                FOR EACH ROW EXECUTE FUNCTION reject_account_audit();
                """);
        using var failedCreation = await admin.SendAsync(HttpMethod.Post, "/api/users", Body("retryable"));
        await ErrorAsync(admin, failedCreation, 500, "internal_error");
        using var failedDeletion = await admin.SendAsync(HttpMethod.Delete, $"/api/users/{fixture.Reader.Id}");
        await ErrorAsync(admin, failedDeletion, 500, "internal_error");
        using var stillLoggedIn = await reader.SendAsync(HttpMethod.Get, "/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, stillLoggedIn.StatusCode);
        await using (var check = fixture.Database.CreateContext())
        {
            Assert.Equal(2, await check.Users.CountAsync());
            Assert.Equal(chat.Id, (await check.Chats.SingleAsync()).Id);
            Assert.Equal("keep message", (await check.ChatMessages.SingleAsync()).Content);
            Assert.Single(await check.GroupMemberships.ToArrayAsync());
            Assert.True(await check.AuthSessions.AnyAsync(session => session.UserId == fixture.Reader.Id));
            Assert.False(await check.AuditEvents.AnyAsync(entry => entry.Action == "user.created" || entry.Action == "user.deleted"));
            await check.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_account_audit ON audit_events; DROP FUNCTION reject_account_audit();");
        }
        using var retryCreate = await admin.SendAsync(HttpMethod.Post, "/api/users", Body("retryable"));
        Assert.Equal(HttpStatusCode.Created, retryCreate.StatusCode);
        using var retryDelete = await admin.SendAsync(HttpMethod.Delete, $"/api/users/{fixture.Reader.Id}");
        Assert.Equal(HttpStatusCode.NoContent, retryDelete.StatusCode);
        await using var final = fixture.Database.CreateContext();
        Assert.Empty(await final.Chats.ToArrayAsync());
        Assert.Empty(await final.ChatMessages.ToArrayAsync());
        Assert.Empty(await final.GroupMemberships.ToArrayAsync());
        Assert.False(await final.AuthSessions.AnyAsync(session => session.UserId == fixture.Reader.Id));
        Assert.Equal(2, await final.AuditEvents.CountAsync(entry => entry.Action == "user.created" || entry.Action == "user.deleted"));
    }

    [PostgreSqlFact]
    public async Task ConcurrentDuplicateCreatesHaveOneAccountAndOneAudit()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<UserResponse?> CreateAsync()
        {
            await using var context = fixture.Database.CreateContext();
            await gate.Task.WaitAsync(deadline.Token);
            return await fixture.Service(context).CreateAsync("same-name", Password, "user", "concurrent-create", deadline.Token);
        }
        var first = CreateAsync(); var second = CreateAsync();
        gate.SetResult();
        var results = await Task.WhenAll(first, second);
        Assert.Single(results, result => result is not null);
        Assert.Single(results, result => result is null);
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(3, await check.Users.CountAsync());
        Assert.Equal("user.created", (await check.AuditEvents.SingleAsync()).Action);
    }

    [PostgreSqlFact]
    public async Task RevokedAdministratorCannotCreateOrDeleteEvenWithTrackedOldRole()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var stale = fixture.Database.CreateContext();
        Assert.Equal("admin", (await stale.Users.SingleAsync(user => user.Id == fixture.Admin.Id)).Role);
        await using (var edit = fixture.Database.CreateContext())
        {
            edit.Users.Add(new AppUser { Username = "other-admin", NormalizedUsername = "OTHER-ADMIN", Role = "admin" });
            await edit.SaveChangesAsync();
            await edit.Users.Where(user => user.Id == fixture.Admin.Id).ExecuteUpdateAsync(set => set.SetProperty(user => user.Role, "user"));
        }
        var service = fixture.Service(stale);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.CreateAsync("forbidden", Password, "admin", "stale-create", default));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.DeleteAsync(fixture.Reader.Id, "stale-delete", default));
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(3, await check.Users.CountAsync());
        Assert.Empty(await check.AuditEvents.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task MembershipGrantAndRevocationApplyToTheNextHttpRequestWithoutNewLogin()
    {
        await using var fixture = await Fixture.CreateAsync();
        var group = new AppGroup { Name = "assigned group" };
        AgentVersion agent;
        await using (var seed = fixture.Database.CreateContext())
        {
            seed.Groups.Add(group); await seed.SaveChangesAsync();
            agent = await new AgentConfigurationService(new EfAgentConfigurationStore(seed)).SaveAsync(fixture.Admin.Id, null,
                PostgresAgentConfigurationTests.Request([], [group.Id], []), "seed-agent", default);
        }
        await using var admin = await fixture.HostAsync(); await LoginAsync(admin, fixture.Admin);
        await using var reader = await fixture.HostAsync(); await LoginAsync(reader, fixture.Reader);
        async Task AssertAgentAsync(HttpStatusCode status)
        {
            using var response = await reader.SendAsync(HttpMethod.Get, $"/api/agents/{agent.AgentId}");
            Assert.Equal(status, response.StatusCode);
        }
        await AssertAgentAsync(HttpStatusCode.NotFound);
        using var grant = await admin.SendAsync(HttpMethod.Put, $"/api/admin/groups/{group.Id}/members",
            JsonSerializer.Serialize(new { userIds = new[] { fixture.Reader.Id } }));
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
        await AssertAgentAsync(HttpStatusCode.OK);
        using var revoke = await admin.SendAsync(HttpMethod.Put, $"/api/admin/groups/{group.Id}/members", """{"userIds":[]}""");
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        await AssertAgentAsync(HttpStatusCode.NotFound);
    }

    private static string Body(string name) => JsonSerializer.Serialize(new { username = name, password = Password, role = "user" });
    private static async Task LoginAsync(Host host, AppUser user) => await LoginAsync(host, AccountService.ToResponse(user));
    private static async Task LoginAsync(Host host, UserResponse user)
    {
        using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = user.Username, password = Password }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
    private static async Task ErrorAsync(Host host, HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var error = JsonNode.Parse(body)!;
        Assert.Equal(code, error["code"]!.GetValue<string>());
        Assert.Equal(host.RequestId, error["requestId"]!.GetValue<string>());
        foreach (var forbidden in new[] { Password, "PRIVATE_ACCOUNT_AUDIT_FAILURE", "stackTrace", "PasswordHash" }) Assert.DoesNotContain(forbidden, body);
    }

    private sealed class Fixture(Database database) : IAsyncDisposable
    {
        public Database Database { get; } = database;
        public AppUser Admin { get; } = new() { Username = "admin", NormalizedUsername = "ADMIN", Role = "admin" };
        public AppUser Reader { get; } = new() { Username = "reader", NormalizedUsername = "READER", Role = "user" };
        public TimeProvider Clock { get; } = new FixedClock();
        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture(await Database.CreateAsync());
            try
            {
                await using var seed = fixture.Database.CreateContext();
                await seed.Database.MigrateAsync();
                var passwords = new UserPasswordHasher();
                foreach (var user in new[] { fixture.Admin, fixture.Reader }) user.PasswordHash = passwords.Hash(user, Password);
                seed.Users.AddRange(fixture.Admin, fixture.Reader);
                await seed.SaveChangesAsync();
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }
        public AccountService Service(ChatDbContext context) => new(new EfAccountStore(context), null!, new UserPasswordHasher(),
            new CurrentUser(Admin.Id), PaginationOptions.Default, null!, SessionLifetimeOptions.Default, Clock, LoginProtectionOptions.Default);
        public Task<Host> HostAsync(ILoggerProvider? logs = null) => Host.StartAsync(logProvider: logs, configureServices: services =>
        {
            services.AddScoped(_ => Database.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
            services.AddSingleton(Clock);
        });
        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
    private sealed class CurrentUser(Guid id) : ICurrentUser
    {
        public Guid UserId => id;
        public Guid SessionId => Guid.Empty;
    }
    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
    }
    private sealed class Logs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Enqueue(formatter(state, exception) + exception);
        public void Dispose() { }
    }
}
