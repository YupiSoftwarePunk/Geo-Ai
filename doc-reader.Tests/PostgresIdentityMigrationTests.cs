using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace doc_reader.Tests;

public sealed class PostgreSqlFactAttribute : FactAttribute
{
    public const string ConnectionVariable = "GEO_AI_TEST_POSTGRES";

    public PostgreSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
            Skip = "Run scripts/smoke-database.ps1 to provide an isolated PostgreSQL server.";
    }
}

[Trait("Category", "PostgreSQL")]
public sealed class PostgresIdentityMigrationTests
{
    private const string LegacyMigration = "20261020084057_AccountsAndChatOwnership";
    private const string CurrentMigration = "20261106114232_DocumentExtractionMetadata";

    [PostgreSqlFact]
    public async Task EmptyDatabaseEnforcesMembershipAndRoleConstraintsAndPersistsAcrossContexts()
    {
        await using var isolated = await IsolatedDatabase.CreateAsync();
        var user = User("member", "user");
        var admin = User("administrator", "admin");
        var firstGroup = new AppGroup { Name = "Геологи", Description = "Тестовая группа" };
        var secondGroup = new AppGroup { Name = "Геологи" }; // Names are not a unique identity.
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync();
            Assert.Equal(new[] { "admin", "auditor", "department_head", "knowledge_admin", "user" }, await database.Roles.OrderBy(role => role.Id).Select(role => role.Id).ToArrayAsync());
            await new EfAccountStore(database).CreateInitialAdminAsync(admin, default);
            database.Users.Add(user);
            database.Groups.AddRange(firstGroup, secondGroup);
            database.GroupMemberships.AddRange(
                Membership(user.Id, firstGroup.Id), Membership(admin.Id, firstGroup.Id), Membership(user.Id, secondGroup.Id));
            await database.SaveChangesAsync();
        }

        await isolated.AssertDatabaseErrorAsync(database =>
        {
            database.GroupMemberships.Add(Membership(user.Id, firstGroup.Id));
            return database.SaveChangesAsync();
        }, PostgresErrorCodes.UniqueViolation);
        await isolated.AssertDatabaseErrorAsync(database =>
        {
            database.GroupMemberships.Add(Membership(Guid.NewGuid(), firstGroup.Id));
            return database.SaveChangesAsync();
        }, PostgresErrorCodes.ForeignKeyViolation);
        await isolated.AssertDatabaseErrorAsync(database =>
        {
            database.GroupMemberships.Add(Membership(user.Id, Guid.NewGuid()));
            return database.SaveChangesAsync();
        }, PostgresErrorCodes.ForeignKeyViolation);
        await isolated.AssertDatabaseErrorAsync(database =>
        {
            database.Groups.Add(new AppGroup { Name = "   " });
            return database.SaveChangesAsync();
        }, PostgresErrorCodes.CheckViolation);
        await isolated.AssertDatabaseErrorAsync(database => database.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO groups (\"Id\", \"Name\", \"Description\", \"CreatedAtUtc\") VALUES ({Guid.Empty}, {"Invalid"}, {""}, {user.CreatedAtUtc})"),
            PostgresErrorCodes.CheckViolation);
        await isolated.AssertDatabaseErrorAsync(database =>
            database.Roles.Where(role => role.Id == "admin").ExecuteDeleteAsync(), PostgresErrorCodes.RestrictViolation);
        await isolated.AssertDatabaseErrorAsync(database =>
        {
            database.Roles.Add(new AppRole { Id = "unknown_role", Name = "Unsupported role" });
            return database.SaveChangesAsync();
        }, PostgresErrorCodes.CheckViolation);
        await isolated.AssertDatabaseErrorAsync(database =>
        {
            database.Users.Add(User("member", "user"));
            return database.SaveChangesAsync();
        }, PostgresErrorCodes.UniqueViolation);

        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync();
            Assert.Equal(3, await database.GroupMemberships.CountAsync());
            Assert.Equal(2, await database.Groups.CountAsync());
            Assert.Equal(2, await database.Users.CountAsync());
            Assert.Equal(14, (await database.Database.GetAppliedMigrationsAsync()).Count());

            // An explicit transaction rolls back both the group and its membership.
            await using (var transaction = await database.Database.BeginTransactionAsync())
            {
                var rolledBackGroup = new AppGroup { Name = "Rolled back" };
                database.Groups.Add(rolledBackGroup);
                database.GroupMemberships.Add(Membership(user.Id, rolledBackGroup.Id));
                await database.SaveChangesAsync();
                await transaction.RollbackAsync();
            }
        }

        await using (var database = isolated.CreateContext())
        {
            Assert.Equal(2, await database.Groups.CountAsync());
            Assert.Equal(3, await database.GroupMemberships.CountAsync());
            await database.Groups.Where(group => group.Id == firstGroup.Id).ExecuteDeleteAsync();
            Assert.Single(await database.GroupMemberships.ToArrayAsync());
            Assert.Equal(2, await database.Users.CountAsync());
            Assert.Equal(5, await database.Roles.CountAsync());
            var accounts = new EfAccountStore(database);
            await using var deletion = await accounts.BeginDeletionAsync(admin.Id, default);
            await accounts.DeleteAsync(admin.Id, (await accounts.FindForDeletionAsync(user.Id, default))!, "identity-delete", DateTime.UtcNow, default);
            await deletion.CommitAsync(default);
            Assert.Empty(await database.GroupMemberships.ToArrayAsync());
            Assert.Single(await database.Groups.ToArrayAsync());
            Assert.Equal(admin.Id, (await database.Users.SingleAsync()).Id);
        }
    }

    [PostgreSqlFact]
    public async Task UpgradeAndRepeatedMigrationPreserveLegacyAccountsSessionsAndChatHistory()
    {
        await using var isolated = await IsolatedDatabase.CreateAsync();
        var admin = User("legacy-admin", "admin");
        var user = User("legacy-user", "user");
        user.FailedLoginAttempts = 3;
        user.LockoutEndUtc = new DateTime(2026, 10, 27, 8, 0, 0, DateTimeKind.Utc);
        var chat = new Chat { UserId = user.Id, Title = "Существующий диалог", CreatedAtUtc = user.CreatedAtUtc, UpdatedAtUtc = user.CreatedAtUtc };
        var legacyChat = new Chat { Title = "Legacy unowned", CreatedAtUtc = user.CreatedAtUtc, UpdatedAtUtc = user.CreatedAtUtc };
        var session = new AuthSession { UserId = user.Id, ExpiresAtUtc = user.CreatedAtUtc.AddHours(8) };
        var message = new ChatMessage
        {
            Id = 9007199254740993,
            ChatId = chat.Id,
            Role = ChatMessageRole.Assistant,
            Content = "Сохранённый ответ",
            CreatedAtUtc = user.CreatedAtUtc,
            Status = ChatMessageStatus.Completed,
            UsedDocuments = true,
            DocumentsSearched = 1,
            Sources = ["legacy.txt"]
        };
        await using (var database = isolated.CreateContext())
        {
            await database.GetService<IMigrator>().MigrateAsync(LegacyMigration);
            database.Users.AddRange(admin, user);
            database.AuthSessions.Add(session);
            await database.SaveChangesAsync();
            // Seed the old schema using only columns that existed in that version.
            foreach (var item in new[] { chat, legacyChat })
                await database.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO chats (\"Id\", \"UserId\", \"Title\", \"CreatedAtUtc\", \"UpdatedAtUtc\") VALUES ({item.Id}, {item.UserId}, {item.Title}, {item.CreatedAtUtc}, {item.UpdatedAtUtc})");
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO chat_messages ("Id", "ChatId", "Role", "Content", "CreatedAtUtc", "UsedDocuments", "DocumentsSearched", "Sources", "Status")
                VALUES ({message.Id}, {message.ChatId}, {message.Role.ToString()}, {message.Content}, {message.CreatedAtUtc},
                    {message.UsedDocuments}, {message.DocumentsSearched}, {message.Sources}, {message.Status.ToString()})
                """);
            await database.Database.MigrateAsync();
        }

        await using (var database = isolated.CreateContext())
        {
            var loaded = await database.Users.SingleAsync(item => item.Id == user.Id);
            Assert.Equal(user.Username, loaded.Username);
            Assert.Equal(user.NormalizedUsername, loaded.NormalizedUsername);
            Assert.Equal(user.PasswordHash, loaded.PasswordHash);
            Assert.Equal(user.Role, loaded.Role);
            Assert.Equal(user.CreatedAtUtc, loaded.CreatedAtUtc);
            Assert.Equal(user.FailedLoginAttempts, loaded.FailedLoginAttempts);
            Assert.Equal(user.LockoutEndUtc, loaded.LockoutEndUtc);
            Assert.Equal("admin", (await database.Users.SingleAsync(item => item.Id == admin.Id)).Role);
            Assert.True(await new EfAccountStore(database).IsSessionValidAsync(user.Id, session.Id, user.CreatedAtUtc, default));
            Assert.Equal(chat.Title, (await database.Chats.SingleAsync(item => item.Id == chat.Id)).Title);
            Assert.Null((await database.Chats.SingleAsync(item => item.Id == legacyChat.Id)).UserId);
            var loadedMessage = await database.ChatMessages.SingleAsync();
            Assert.Equal(message.Id, loadedMessage.Id);
            Assert.Equal(message.Content, loadedMessage.Content);
            Assert.Equal(message.Sources, loadedMessage.Sources);
            Assert.Equal(message.CreatedAtUtc, loadedMessage.CreatedAtUtc);
            Assert.Equal(message.Status, loadedMessage.Status);
            Assert.True(loadedMessage.UsedDocuments);
            Assert.Equal(1, loadedMessage.DocumentsSearched);

            // Reapplying migrations must preserve operator-edited role metadata too.
            var role = await database.Roles.SingleAsync(item => item.Id == "user");
            role.Description = "Сохранённое описание роли";
            database.Groups.Add(new AppGroup { Name = "Существующая группа" });
            await database.SaveChangesAsync();
            await database.Database.MigrateAsync();
            Assert.Equal(CurrentMigration, (await database.Database.GetAppliedMigrationsAsync()).Last());
        }

        await using (var database = isolated.CreateContext())
        {
            Assert.Equal(2, await database.Users.CountAsync());
            Assert.Equal(2, await database.Chats.CountAsync());
            Assert.Single(await database.AuthSessions.ToArrayAsync());
            Assert.Single(await database.ChatMessages.ToArrayAsync());
            Assert.Single(await database.Groups.ToArrayAsync());
            Assert.Equal("Сохранённое описание роли", (await database.Roles.SingleAsync(item => item.Id == "user")).Description);
        }
    }

    [PostgreSqlFact]
    public async Task FailedMigrationRollsBackDdlAndCanBeRetriedAfterResolvingTheConflict()
    {
        await using var isolated = await IsolatedDatabase.CreateAsync();
        await using var database = isolated.CreateContext();
        await database.GetService<IMigrator>().MigrateAsync(LegacyMigration);
        database.Users.Add(User("existing-admin", "admin"));
        await database.SaveChangesAsync();
        // Simulate an operator-created table conflicting with the next migration.
        await database.Database.ExecuteSqlRawAsync("CREATE TABLE roles (sentinel integer)");
        var error = await Assert.ThrowsAsync<PostgresException>(() => database.Database.MigrateAsync());
        Assert.Equal(PostgresErrorCodes.DuplicateTable, error.SqlState);
        Assert.Equal(2, (await database.Database.GetAppliedMigrationsAsync()).Count());
        Assert.Single(await database.Users.ToArrayAsync());
        await using (var connection = new NpgsqlConnection(isolated.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT to_regclass('groups') IS NULL AND to_regclass('group_memberships') IS NULL", connection);
            Assert.Equal(true, await command.ExecuteScalarAsync());
        }
        await database.Database.ExecuteSqlRawAsync("DROP TABLE roles");
        await database.Database.MigrateAsync();
        Assert.Equal(14, (await database.Database.GetAppliedMigrationsAsync()).Count());
        Assert.Equal(5, await database.Roles.CountAsync());
        Assert.Single(await database.Users.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task ExpandingTwoRoleCatalogPreservesMembershipAndNeverSilentlyDemotesAccounts()
    {
        const string previous = "20261027103712_UsersGroupsAndRoles";
        await using var isolated = await IsolatedDatabase.CreateAsync();
        var user = User("legacy-member", "user");
        var admin = User("legacy-system-admin", "admin");
        var group = new AppGroup { Name = "Назначенная группа" };
        await using (var database = isolated.CreateContext())
        {
            await database.GetService<IMigrator>().MigrateAsync(previous);
            database.Users.AddRange(user, admin);
            database.Groups.Add(group);
            database.GroupMemberships.Add(Membership(user.Id, group.Id));
            await database.SaveChangesAsync();
            await database.Database.MigrateAsync();
            // Seed role-migration data directly: administrative commands now also create audit rows,
            // which correctly prevent the later document schema's destructive Down.
            database.Users.AddRange(new[] { "department_head", "knowledge_admin", "auditor" }.Select(role => User(role, role)));
            await database.SaveChangesAsync();
        }
        await using (var database = isolated.CreateContext())
        {
            Assert.Equal(5, await database.Roles.CountAsync());
            Assert.Equal(5, await database.Users.CountAsync());
            Assert.Single(await database.GroupMemberships.ToArrayAsync());
            Assert.Equal("user", (await database.Users.SingleAsync(item => item.Id == user.Id)).Role);
            Assert.Equal("admin", (await database.Users.SingleAsync(item => item.Id == admin.Id)).Role);
            // Remove only the later empty document schema before exercising the role migration's own Down.
            await database.GetService<IMigrator>().MigrateAsync("20261027105519_SpecificationRolesAndAccess");
            var error = await Assert.ThrowsAsync<PostgresException>(() => database.GetService<IMigrator>().MigrateAsync(previous));
            Assert.Equal(PostgresErrorCodes.RestrictViolation, error.SqlState);
        }
        await using (var database = isolated.CreateContext())
        {
            Assert.Equal(5, await database.Roles.CountAsync());
            Assert.Equal(5, await database.Users.CountAsync());
            Assert.Equal(4, (await database.Database.GetAppliedMigrationsAsync()).Count());
            Assert.Equal(3, await database.Users.CountAsync(item => item.Role != "user" && item.Role != "admin"));
            Assert.Single(await database.GroupMemberships.ToArrayAsync());
        }
    }

    private static AppUser User(string name, string role) => new()
    {
        Username = name,
        NormalizedUsername = name.ToUpperInvariant(),
        Role = role,
        PasswordHash = "SYNTHETIC_TEST_HASH",
        CreatedAtUtc = new DateTime(2026, 10, 27, 7, 0, 0, DateTimeKind.Utc)
    };

    private static GroupMembership Membership(Guid userId, Guid groupId) => new() { UserId = userId, GroupId = groupId };

    internal sealed class IsolatedDatabase(string adminConnection, string name) : IAsyncDisposable
    {
        // Reuse sockets within this database; the suite otherwise exhausts Windows
        // ephemeral ports during repeated authorization checks. Pools never cross databases.
        public string ConnectionString { get; } = new NpgsqlConnectionStringBuilder(adminConnection) { Database = name, Pooling = true }.ConnectionString;

        public ChatDbContext CreateContext() => new(new DbContextOptionsBuilder<ChatDbContext>().UseNpgsql(ConnectionString).Options);

        public static async Task<IsolatedDatabase> CreateAsync()
        {
            var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgreSqlFactAttribute.ConnectionVariable)) { Pooling = true };
            var name = "geo_ai_migration_" + Guid.NewGuid().ToString("N");
            await using var connection = new NpgsqlConnection(settings.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync();
            return new IsolatedDatabase(settings.ConnectionString, name);
        }

        public async Task AssertDatabaseErrorAsync(Func<ChatDbContext, Task> action, string sqlState)
        {
            await using var database = CreateContext();
            var error = await Record.ExceptionAsync(() => action(database));
            Assert.NotNull(error);
            var postgres = error as PostgresException ?? error.InnerException as PostgresException;
            Assert.NotNull(postgres);
            Assert.Equal(sqlState, postgres.SqlState);
        }

        public async ValueTask DisposeAsync()
        {
            // Only the generated database created by this instance can be dropped.
            if (!name.StartsWith("geo_ai_migration_", StringComparison.Ordinal) ||
                !Guid.TryParseExact(name["geo_ai_migration_".Length..], "N", out _))
                throw new InvalidOperationException("Unexpected test database name.");
            using var pooled = new NpgsqlConnection(ConnectionString);
            NpgsqlConnection.ClearPool(pooled);
            await using var connection = new NpgsqlConnection(adminConnection);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP DATABASE \"{name}\" WITH (FORCE)", connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
