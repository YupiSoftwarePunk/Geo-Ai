using doc_reader.Application.DTO.Agents;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresAgentConfigurationTests
{
    private const string PreviousMigration = "20261027114526_DocumentAccessAndProvenance";

    [PostgreSqlFact]
    public async Task UpgradePreservesExistingDataAndStoresFullVersionedSettingsAcrossContexts()
    {
        await using var fixture = await Fixture.CreateAsync(upgradeFromPrevious: true);
        var source = await fixture.SourceAsync(users: [fixture.KnowledgeAdmin.Id]);
        var request = Request([fixture.Reader.Id], [fixture.Group.Id], [source.Id]);
        var first = await fixture.SaveAsync(null, request);
        var second = await fixture.SaveAsync(first.AgentId, request with
        {
            SystemInstructions = "SECOND_PRIVATE_INSTRUCTIONS",
            Model = new("different-model", null, null, null),
            Access = new([], []),
            KnowledgeSourceIds = [],
            Status = AgentStatus.Disabled
        });
        Assert.NotEqual(first.Id, second.Id);
        await using var database = fixture.Database.CreateContext();
        await database.Database.MigrateAsync();
        var versions = await new EfAgentConfigurationStore(database).GetVersionsAsync(fixture.Admin.Id, first.AgentId, default);
        Assert.Equal(new long[] { 1, 2 }, versions.Select(version => version.Number));
        var saved = versions[0];
        Assert.Equal("Геолог", saved.Name);
        Assert.Equal(request.Description, saved.Description);
        Assert.Equal(request.SystemInstructions, saved.SystemInstructions);
        Assert.Equal(request.Model.Model, saved.Model);
        Assert.Equal(request.Model.ContextTokens, saved.ContextTokens);
        Assert.Equal(request.Model.Temperature, saved.Temperature);
        Assert.Equal(request.Model.MaxOutputTokens, saved.MaxOutputTokens);
        Assert.Equal(request.ResponseFormat, saved.ResponseFormat);
        Assert.Equal(new[] { "calculator" }, saved.AllowedTools);
        Assert.Equal(new[] { fixture.Reader.Id }, saved.UserIds);
        Assert.Equal(new[] { fixture.Group.Id }, saved.GroupIds);
        Assert.Equal(source.Id, Assert.Single(saved.KnowledgeSources).KnowledgeSourceId);
        Assert.Equal(fixture.Admin.Id, saved.UpdatedByUserId);
        Assert.True(saved.UpdatedAtUtc <= versions[1].UpdatedAtUtc);
        Assert.Null(versions[1].ContextTokens);
        Assert.Null(versions[1].Temperature);
        Assert.Null(versions[1].MaxOutputTokens);
        Assert.Empty(await database.AgentUserAccess.ToArrayAsync());
        Assert.Empty(await database.AgentGroupAccess.ToArrayAsync());
        Assert.Null(await new EfAgentConfigurationStore(database).GetAvailableAsync(fixture.Reader.Id, first.AgentId, default));
        Assert.Equal("EXISTING_CHAT", (await database.Chats.SingleAsync()).Title);
        var message = await database.ChatMessages.SingleAsync();
        Assert.Equal(9007199254740993, message.Id);
        Assert.Equal("EXISTING_MESSAGE", message.Content);
        Assert.Equal("existing.txt", (await database.Documents.SingleAsync()).RelativePath);
        Assert.Equal("EXISTING_HASH", (await database.Users.SingleAsync(user => user.Id == fixture.Reader.Id)).PasswordHash);
        Assert.Equal(25, (await database.Database.GetAppliedMigrationsAsync()).Count());
        var audit = await database.AuditEvents.Where(entry => entry.EntityType == "agent").OrderBy(entry => entry.OccurredAtUtc).ToArrayAsync();
        Assert.Equal(2, audit.Length);
        Assert.All(audit, entry => Assert.Equal(fixture.Admin.Id, entry.ActorUserId));
        Assert.Contains(first.Id.ToString(), audit[0].Changes!);
        Assert.DoesNotContain("PRIVATE_INSTRUCTIONS", string.Join("", audit.Select(entry => entry.Changes)));
        Assert.True(await new EfAccountStore(database).HasAuthoredConfigurationAsync(fixture.Admin.Id, default));
        Assert.False(await new EfAccountStore(database).HasAuthoredConfigurationAsync(fixture.Reader.Id, default));
    }

    [PostgreSqlFact]
    public async Task AgentUseSourceManagementAndDocumentReadingRemainSeparateWithImmediateRevocation()
    {
        await using var fixture = await Fixture.CreateAsync();
        var source = await fixture.SourceAsync(groups: [fixture.Group.Id]);
        var config = await fixture.SaveAsync(null, Request([], [fixture.Group.Id], [source.Id]));
        await using var database = fixture.Database.CreateContext();
        var agents = new EfAgentConfigurationStore(database);
        var sources = new EfKnowledgeSourceStore(database);
        // This test isolates the ACL matrix using an explicitly common agent.
        database.DepartmentSharedAgents.Add(new DepartmentSharedAgent { AgentId = config.AgentId });
        await database.SaveChangesAsync();
        foreach (var user in new[] { fixture.Reader, fixture.Head, fixture.KnowledgeAdmin })
            Assert.NotNull(await agents.GetAvailableAsync(user.Id, config.AgentId, default));
        Assert.Null(await agents.GetAvailableAsync(fixture.Admin.Id, config.AgentId, default));
        Assert.Null(await agents.GetAvailableAsync(fixture.Auditor.Id, config.AgentId, default));
        Assert.Null(await agents.GetAvailableAsync(Guid.NewGuid(), config.AgentId, default));
        Assert.True(await sources.CanManageAsync(fixture.KnowledgeAdmin.Id, source.Id, default));
        foreach (var user in new[] { fixture.Reader, fixture.Head, fixture.Auditor, fixture.Admin })
            Assert.False(await sources.CanManageAsync(user.Id, source.Id, default));
        Assert.Empty(await new EfDocumentCatalogStore(database).ReadableAsync(fixture.KnowledgeAdmin.Id, default));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => agents.GetVersionsAsync(fixture.Reader.Id, config.AgentId, default));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.SaveAsync(config.AgentId, Request([], [], []), fixture.KnowledgeAdmin.Id));
        await database.GroupMemberships.Where(member => member.GroupId == fixture.Group.Id && member.UserId == fixture.Reader.Id).ExecuteDeleteAsync();
        Assert.Null(await agents.GetAvailableAsync(fixture.Reader.Id, config.AgentId, default));
        await database.Users.Where(user => user.Id == fixture.KnowledgeAdmin.Id).ExecuteUpdateAsync(setters => setters.SetProperty(user => user.Role, "auditor"));
        Assert.False(await sources.CanManageAsync(fixture.KnowledgeAdmin.Id, source.Id, default));
        Assert.Null(await agents.GetAvailableAsync(fixture.KnowledgeAdmin.Id, config.AgentId, default));
        await fixture.SaveAsync(config.AgentId, Request([fixture.Head.Id], [], []) with { Status = AgentStatus.Draft });
        Assert.Null(await agents.GetAvailableAsync(fixture.Head.Id, config.AgentId, default)); // No fallback to an older active version.
        await fixture.SaveAsync(config.AgentId, Request([fixture.Admin.Id], [], []));
        Assert.NotNull(await agents.GetAvailableAsync(fixture.Admin.Id, config.AgentId, default));
        Assert.Null(await agents.GetAvailableAsync(fixture.Head.Id, config.AgentId, default));
    }

    [PostgreSqlFact]
    public async Task InvalidReferencesAndDuplicateVersionsRollBackSettingsGrantsAndAuditTogether()
    {
        await using var fixture = await Fixture.CreateAsync();
        var source = await fixture.SourceAsync(users: [fixture.KnowledgeAdmin.Id]);
        var request = Request([fixture.Reader.Id], [], [source.Id]);
        var first = await fixture.SaveAsync(null, request);
        var missingGroup = await Assert.ThrowsAsync<DbUpdateException>(() => fixture.SaveAsync(first.AgentId, request with { Access = new([], [Guid.NewGuid()]) }));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(missingGroup.InnerException).SqlState);
        var missingSource = await Assert.ThrowsAsync<DbUpdateException>(() => fixture.SaveAsync(first.AgentId, request with { KnowledgeSourceIds = [Guid.NewGuid()] }));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(missingSource.InnerException).SqlState);
        await fixture.Database.AssertDatabaseErrorAsync(database =>
        {
            database.AgentVersions.Add(new AgentVersion { AgentId = first.AgentId, Number = 1, Name = "duplicate", Model = "model", ResponseFormat = "text", UpdatedByUserId = fixture.Admin.Id });
            return database.SaveChangesAsync();
        }, PostgresErrorCodes.UniqueViolation);
        await fixture.Database.AssertDatabaseErrorAsync(database =>
            database.KnowledgeSources.Where(item => item.Id == source.Id).ExecuteDeleteAsync(), PostgresErrorCodes.RestrictViolation);
        await fixture.Database.AssertDatabaseErrorAsync(database =>
        {
            database.KnowledgeSources.Add(new KnowledgeSource { Name = "   ", UpdatedByUserId = fixture.Admin.Id });
            return database.SaveChangesAsync();
        }, PostgresErrorCodes.CheckViolation);
        await fixture.Database.AssertDatabaseErrorAsync(database => database.Users.Where(user => user.Id == fixture.Admin.Id).ExecuteDeleteAsync(), PostgresErrorCodes.RestrictViolation);
        await using var check = fixture.Database.CreateContext();
        Assert.Single(await check.AgentVersions.ToArrayAsync());
        Assert.Equal(fixture.Reader.Id, (await check.AgentUserAccess.SingleAsync()).UserId);
        Assert.Empty(await check.AgentGroupAccess.ToArrayAsync());
        Assert.Equal(2, await check.AuditEvents.CountAsync()); // Source + successful agent edit only.
        Assert.NotNull(await new EfAgentConfigurationStore(check).GetAvailableAsync(fixture.Reader.Id, first.AgentId, default));
    }

    [PostgreSqlFact]
    public async Task ConcurrentEditsAppendDistinctVersionsAndPopulatedDowngradeIsRejected()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.SaveAsync(null, Request([fixture.Reader.Id], [], []));
        var edits = await Task.WhenAll(
            fixture.SaveAsync(first.AgentId, Request([fixture.Head.Id], [], []) with { Name = "edit-one" }),
            fixture.SaveAsync(first.AgentId, Request([fixture.KnowledgeAdmin.Id], [], []) with { Name = "edit-two" }));
        Assert.Equal(new long[] { 2, 3 }, edits.Select(version => version.Number).Order());
        await using var database = fixture.Database.CreateContext();
        var versions = await new EfAgentConfigurationStore(database).GetVersionsAsync(fixture.Admin.Id, first.AgentId, default);
        Assert.Equal(3, versions.Count);
        Assert.Equal(new long[] { 1, 2, 3 }, versions.Select(version => version.Number));
        Assert.Equal(versions[^1].UserIds, await database.AgentUserAccess.Select(access => access.UserId).ToArrayAsync());
        Assert.Equal(3, await database.AuditEvents.CountAsync());
        var error = await Assert.ThrowsAsync<PostgresException>(() => database.GetService<IMigrator>().MigrateAsync(PreviousMigration));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(3, await database.AgentVersions.CountAsync());
        Assert.Equal(6, (await database.Database.GetAppliedMigrationsAsync()).Count());
    }

    [PostgreSqlFact]
    public async Task SourceEditsReplaceAssignmentsAndAuditAtomicallyWithoutLosingExistingConfiguration()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var database = fixture.Database.CreateContext();
        var service = new KnowledgeSourceService(new EfKnowledgeSourceStore(database));
        var source = await service.SaveAsync(fixture.Admin.Id, null, "Источник", "first", true, [fixture.KnowledgeAdmin.Id], [], "source-first", default);
        await service.SaveAsync(fixture.Admin.Id, source.Id, "Источник", "second", false, [fixture.KnowledgeAdmin.Id], [], "source-second", default);
        Assert.Equal(2, source.ChangeVersion);
        Assert.Equal(1, await database.KnowledgeSourceUserAccess.CountAsync());
        Assert.True(await new EfKnowledgeSourceStore(database).CanManageAsync(fixture.KnowledgeAdmin.Id, source.Id, default)); // Disabled sources can be maintained.
        await using (var failedContext = fixture.Database.CreateContext())
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => new KnowledgeSourceService(new EfKnowledgeSourceStore(failedContext))
                .SaveAsync(fixture.Admin.Id, source.Id, "bad edit", "bad", true, [], [Guid.NewGuid()], "source-failed", default));
        }
        await using var check = fixture.Database.CreateContext();
        var persisted = await check.KnowledgeSources.SingleAsync();
        Assert.Equal("second", persisted.Description);
        Assert.False(persisted.IsEnabled);
        Assert.Equal(2, persisted.ChangeVersion);
        Assert.True(await new EfKnowledgeSourceStore(check).CanManageAsync(fixture.KnowledgeAdmin.Id, source.Id, default));
        Assert.Equal(2, await check.AuditEvents.CountAsync());
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new KnowledgeSourceService(new EfKnowledgeSourceStore(check))
            .SaveAsync(fixture.KnowledgeAdmin.Id, source.Id, "unauthorized", "", true, [], [], "denied", default));
    }

    internal static SaveAgentRequest Request(Guid[] users, Guid[] groups, Guid[] sources) =>
        new("Геолог", "Описание", AgentStatus.Active, "FIRST_PRIVATE_INSTRUCTIONS", new("configured-model", 8192, 0.25, 1234),
            sources, ["calculator", "calculator"], new(users, groups), "Вывод, обоснование, источники, ограничения");

    private sealed class Fixture(Database database) : IAsyncDisposable
    {
        public Database Database { get; } = database;
        public AppUser Admin { get; } = User("admin", "admin");
        public AppUser Reader { get; } = User("reader", "user");
        public AppUser Head { get; } = User("head", "department_head");
        public AppUser KnowledgeAdmin { get; } = User("knowledge", "knowledge_admin");
        public AppUser Auditor { get; } = User("auditor", "auditor");
        public AppGroup Group { get; } = new() { Name = "Отдел" };

        public static async Task<Fixture> CreateAsync(bool upgradeFromPrevious = false)
        {
            var fixture = new Fixture(await Database.CreateAsync());
            try
            {
                await using var database = fixture.Database.CreateContext();
                if (upgradeFromPrevious) await database.GetService<IMigrator>().MigrateAsync(PreviousMigration);
                else await database.Database.MigrateAsync();
                database.Users.AddRange(fixture.Admin, fixture.Reader, fixture.Head, fixture.KnowledgeAdmin, fixture.Auditor);
                database.Groups.Add(fixture.Group);
                database.GroupMemberships.AddRange(new[] { fixture.Reader, fixture.Head, fixture.KnowledgeAdmin, fixture.Auditor }
                    .Select(user => new GroupMembership { GroupId = fixture.Group.Id, UserId = user.Id }));
                if (upgradeFromPrevious)
                {
                    var chat = new Chat { UserId = fixture.Reader.Id, Title = "EXISTING_CHAT", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
                    await database.SaveChangesAsync();
                    await database.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO chats (\"Id\", \"UserId\", \"Title\", \"CreatedAtUtc\", \"UpdatedAtUtc\") VALUES ({chat.Id}, {chat.UserId}, {chat.Title}, {chat.CreatedAtUtc}, {chat.UpdatedAtUtc})");
                    await LegacyChatMessages.InsertAsync(database, [new ChatMessage { Id = 9007199254740993, ChatId = chat.Id, Content = "EXISTING_MESSAGE", Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Completed, CreatedAtUtc = DateTime.UtcNow }]);
                    await database.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO documents (\"Id\", \"OwnerId\", \"RelativePath\", \"ContentHash\", \"IsEnabled\", \"AccessVersion\", \"CreatedAtUtc\") VALUES ({Guid.NewGuid()}, {fixture.Reader.Id}, {"existing.txt"}, {new string('a', 64)}, {true}, {1L}, {DateTime.UtcNow})");
                }
                await database.SaveChangesAsync();
                if (upgradeFromPrevious) await database.Database.MigrateAsync();
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }

        public async Task<KnowledgeSource> SourceAsync(Guid[]? users = null, Guid[]? groups = null)
        {
            await using var database = Database.CreateContext();
            return await new KnowledgeSourceService(new EfKnowledgeSourceStore(database)).SaveAsync(Admin.Id, null, "Книги", "Логический источник", true, users ?? [], groups ?? [], "source-create", default);
        }

        public async Task<AgentVersion> SaveAsync(Guid? id, SaveAgentRequest request, Guid? actorId = null)
        {
            await using var database = Database.CreateContext();
            return await new AgentConfigurationService(new EfAgentConfigurationStore(database)).SaveAsync(actorId ?? Admin.Id, id, request, "agent-save", default);
        }

        private static AppUser User(string name, string role) => new() { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role, PasswordHash = "EXISTING_HASH" };
        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}
