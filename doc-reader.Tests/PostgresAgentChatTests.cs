using System.Net;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresAgentChatTests
{
    private const string PreviousMigration = "20261027125421_AgentsAndKnowledgeSources";

    [PostgreSqlFact]
    public async Task UpgradeKeepsLegacyHistoryAndLargeMessageIdsWhileOldHttpRoutesRejectBoundChats()
    {
        await using var fixture = await Fixture.CreateAsync(PreviousMigration);
        var legacyId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await using (var database = fixture.Database.CreateContext())
        {
            await database.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO chats (\"Id\", \"UserId\", \"Title\", \"CreatedAtUtc\", \"UpdatedAtUtc\") VALUES ({legacyId}, {fixture.Reader.Id}, {"LEGACY"}, {now}, {now})");
            await database.SaveChangesAsync();
            await LegacyChatMessages.InsertAsync(database, [new ChatMessage { Id = 9007199254740993, ChatId = legacyId, Content = "LEGACY_MESSAGE", Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Completed, DocumentAccessTracked = true, CreatedAtUtc = now }]);
            await database.SaveChangesAsync();
            await database.Database.MigrateAsync();
        }
        var version = await fixture.SaveVersionAsync();
        var bound = await fixture.CreateChatAsync(version.AgentId);
        Assert.NotNull(bound);
        await using (var database = fixture.Database.CreateContext())
        {
            await database.Database.MigrateAsync();
            var legacy = await database.Chats.SingleAsync(chat => chat.Id == legacyId);
            Assert.Null(legacy.AgentId); Assert.Null(legacy.AgentVersionId);
            Assert.Equal(fixture.Reader.Id, legacy.UserId);
            var pinned = await database.Chats.SingleAsync(chat => chat.Id == bound.Id);
            Assert.Equal(version.AgentId, pinned.AgentId); Assert.Equal(version.Id, pinned.AgentVersionId);
            Assert.Equal(9007199254740993, (await database.ChatMessages.SingleAsync()).Id);
            Assert.Equal(27, (await database.Database.GetAppliedMigrationsAsync()).Count());
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfChatStore(database).GetHistoryAsync(fixture.Reader.Id, bound.Id, 0, 10, default));
        }
        await using var host = await ApiErrorHttpTests.TestHost.StartAsync(failGeneration: false, configureServices: services =>
        {
            services.AddScoped<ChatDbContext>(_ => fixture.Database.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IChatStore, EfChatStore>();
        });
        using (var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"reader","password":"BINDING_TEST_PASSWORD"}"""))
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using (var messages = await host.SendAsync(HttpMethod.Get, $"/api/chats/{legacyId}/messages"))
        {
            Assert.Equal(HttpStatusCode.OK, messages.StatusCode);
            using var body = JsonDocument.Parse(await messages.Content.ReadAsStringAsync());
            Assert.Equal("9007199254740993", body.RootElement[0].GetProperty("id").GetString());
            Assert.Equal("LEGACY_MESSAGE", body.RootElement[0].GetProperty("content").GetString());
        }
        using (var listing = await host.SendAsync(HttpMethod.Get, "/api/chats"))
        {
            using var body = JsonDocument.Parse(await listing.Content.ReadAsStringAsync());
            Assert.Equal(legacyId, Assert.Single(body.RootElement.EnumerateArray()).GetProperty("id").GetGuid());
        }
        using (var detail = await host.SendAsync(HttpMethod.Get, $"/api/chats/{bound.Id}")) Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        using (var messages = await host.SendAsync(HttpMethod.Get, $"/api/chats/{bound.Id}/messages")) Assert.Equal(HttpStatusCode.NotFound, messages.StatusCode);
        using (var send = await host.SendAsync(HttpMethod.Post, $"/api/chats/{bound.Id}/messages", """{"prompt":"question","useDocuments":false}""")) Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
        using (var delete = await host.SendAsync(HttpMethod.Delete, $"/api/chats/{bound.Id}")) Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(0, host.Generator.Calls);
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(2, await check.Chats.CountAsync());
        Assert.Single(await check.ChatMessages.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task NewChatsPinLatestAssignedVersionAndExistingBindingsSurviveEditsAndRevocation()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.SaveVersionAsync();
        var firstChat = await fixture.CreateChatAsync(first.AgentId);
        Assert.NotNull(firstChat);
        await using (var database = fixture.Database.CreateContext())
        {
            var store = new EfAgentChatStore(database);
            Assert.Null(await store.CreateAsync(fixture.Admin.Id, first.AgentId, "unassigned creator", default));
            Assert.Null(await store.CreateAsync(fixture.Auditor.Id, first.AgentId, "assigned auditor", default));
            Assert.Null(await store.CreateAsync(Guid.NewGuid(), first.AgentId, "unknown user", default));
        }
        var second = await fixture.SaveVersionAsync(first.AgentId);
        var secondChat = await fixture.CreateChatAsync(first.AgentId);
        Assert.NotNull(secondChat);
        await fixture.SaveVersionAsync(first.AgentId, AgentStatus.Disabled);
        Assert.Null(await fixture.CreateChatAsync(first.AgentId));
        await fixture.SaveVersionAsync(first.AgentId, AgentStatus.Active, assigned: false);
        Assert.Null(await fixture.CreateChatAsync(first.AgentId));
        Assert.Null(await fixture.CreateChatAsync(Guid.NewGuid()));
        await using var check = fixture.Database.CreateContext();
        var chats = await check.Chats.AsNoTracking().ToArrayAsync();
        Assert.Equal(2, chats.Length);
        Assert.Equal(first.Id, chats.Single(chat => chat.Id == firstChat.Id).AgentVersionId);
        Assert.Equal(second.Id, chats.Single(chat => chat.Id == secondChat.Id).AgentVersionId);
        Assert.All(chats, chat => Assert.Equal(fixture.Reader.Id, chat.UserId));
    }

    [PostgreSqlFact]
    public async Task ForeignKeysRequireMatchingVersionAndBindingsCannotBeReassignedOrSilentlyDropped()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.SaveVersionAsync();
        var other = await fixture.SaveVersionAsync();
        var chat = await fixture.CreateChatAsync(first.AgentId);
        Assert.NotNull(chat);
        await fixture.Database.AssertDatabaseErrorAsync(database =>
        {
            database.Chats.Add(new Chat { UserId = fixture.Reader.Id, AgentId = first.AgentId, AgentVersionId = other.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow });
            return database.SaveChangesAsync();
        }, PostgresErrorCodes.ForeignKeyViolation);
        await fixture.Database.AssertDatabaseErrorAsync(database =>
        {
            database.Chats.Add(new Chat { UserId = fixture.Reader.Id, AgentId = first.AgentId, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow });
            return database.SaveChangesAsync();
        }, PostgresErrorCodes.CheckViolation);
        await fixture.Database.AssertDatabaseErrorAsync(database => database.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE chats SET \"AgentId\" = {other.AgentId}, \"AgentVersionId\" = {other.Id} WHERE \"Id\" = {chat.Id}"), PostgresErrorCodes.CheckViolation);
        await fixture.Database.AssertDatabaseErrorAsync(database => database.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE chats SET \"AgentId\" = NULL, \"AgentVersionId\" = NULL WHERE \"Id\" = {chat.Id}"), PostgresErrorCodes.CheckViolation);
        await fixture.Database.AssertDatabaseErrorAsync(database => database.AgentVersions.Where(version => version.Id == first.Id).ExecuteDeleteAsync(), PostgresErrorCodes.RestrictViolation);
        await using var check = fixture.Database.CreateContext();
        // Ordinary metadata updates remain possible; the trigger only protects the binding.
        await check.Chats.Where(item => item.Id == chat.Id).ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Title, "renamed"));
        var error = await Assert.ThrowsAsync<PostgresException>(() => check.GetService<IMigrator>().MigrateAsync(PreviousMigration));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(first.Id, (await check.Chats.SingleAsync()).AgentVersionId);
        Assert.Equal("renamed", (await check.Chats.SingleAsync()).Title);
        Assert.Equal(7, (await check.Database.GetAppliedMigrationsAsync()).Count());
    }

    private sealed class Fixture(Database database) : IAsyncDisposable
    {
        public Database Database { get; } = database;
        public AppUser Admin { get; } = User("admin", "admin");
        public AppUser Reader { get; } = User("reader", "user");
        public AppUser Auditor { get; } = User("auditor", "auditor");

        public static async Task<Fixture> CreateAsync(string? migration = null)
        {
            var fixture = new Fixture(await Database.CreateAsync());
            try
            {
                await using var database = fixture.Database.CreateContext();
                if (migration is null) await database.Database.MigrateAsync();
                else await database.GetService<IMigrator>().MigrateAsync(migration);
                database.Users.AddRange(fixture.Admin, fixture.Reader, fixture.Auditor);
                await database.SaveChangesAsync();
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }

        public async Task<AgentVersion> SaveVersionAsync(Guid? agentId = null, AgentStatus status = AgentStatus.Active, bool assigned = true)
        {
            await using var database = Database.CreateContext();
            return await new AgentConfigurationService(new EfAgentConfigurationStore(database)).SaveAsync(Admin.Id, agentId,
                PostgresAgentConfigurationTests.Request(assigned ? [Reader.Id, Auditor.Id] : [], [], []) with { Status = status }, "binding-config", default);
        }

        public async Task<AgentChatResponse?> CreateChatAsync(Guid agentId)
        {
            await using var database = Database.CreateContext();
            return await new AgentChatService(new EfAgentChatStore(database), new CurrentUser(Reader.Id), new ApplicationServicesTests.FakeDocuments(),
                doc_reader.Application.Options.PaginationOptions.Default, new EmptyAgentDocuments(), new AllowGenerationAccess()).CreateAsync(new(agentId, " Test chat "), default);
        }

        private static AppUser User(string name, string role)
        {
            var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
            user.PasswordHash = new UserPasswordHasher().Hash(user, "BINDING_TEST_PASSWORD");
            return user;
        }
        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    private sealed class CurrentUser(Guid userId) : ICurrentUser
    {
        public Guid UserId => userId;
        public Guid SessionId => Guid.Empty;
    }
}
