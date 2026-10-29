using System.Text.Json;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresGroupMembershipTests
{
    [PostgreSqlFact]
    public async Task ReplacementDeduplicatesPreservesExistingDatesAndAuditsOnlyChanges()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.ReplaceAsync(fixture.First.Id, [fixture.Member.Id, fixture.Member.Id]);
        Assert.Equal(new[] { fixture.Member.Id }, first);
        await using var database = fixture.Database.CreateContext();
        var addedAt = (await database.GroupMemberships.SingleAsync()).AddedAtUtc;
        await fixture.ReplaceAsync(fixture.First.Id, [fixture.Other.Id, fixture.Member.Id]);
        await fixture.ReplaceAsync(fixture.First.Id, [fixture.Member.Id, fixture.Other.Id, fixture.Member.Id]);
        Assert.Equal(addedAt, (await database.GroupMemberships.AsNoTracking().SingleAsync(member => member.UserId == fixture.Member.Id)).AddedAtUtc);
        Assert.Equal(2, await database.AuditEvents.CountAsync());
        await fixture.ReplaceAsync(fixture.First.Id, []);
        Assert.Empty(await database.GroupMemberships.AsNoTracking().ToArrayAsync());
        var audits = await database.AuditEvents.OrderBy(entry => entry.OccurredAtUtc).ToArrayAsync();
        Assert.Equal(3, audits.Length);
        Assert.All(audits, entry =>
        {
            Assert.Equal(fixture.Admin.Id, entry.ActorUserId);
            Assert.Equal("group.members_replaced", entry.Action);
            Assert.Equal("group", entry.EntityType);
            Assert.Equal(fixture.First.Id.ToString(), entry.EntityId);
            Assert.Equal("membership-test", entry.RequestId);
            Assert.DoesNotContain("PRIVATE_PASSWORD_HASH", entry.Changes!);
        });
        using var changes = JsonDocument.Parse(audits[^1].Changes!);
        Assert.Empty(changes.RootElement.GetProperty("Users").EnumerateArray());
        Assert.Equal(2, changes.RootElement.GetProperty("Removed").GetArrayLength());
    }

    [PostgreSqlFact]
    public async Task OnlyCurrentSystemAdministratorCanChangeMembership()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.ReplaceAsync(fixture.First.Id, [fixture.Member.Id]);
        await using var database = fixture.Database.CreateContext();
        foreach (var role in new[] { "user", "department_head", "knowledge_admin", "auditor" })
        {
            await database.Users.Where(user => user.Id == fixture.Other.Id).ExecuteUpdateAsync(setters => setters.SetProperty(user => user.Role, role));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.ReplaceAsync(fixture.First.Id, [], fixture.Other.Id));
        }
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.ReplaceAsync(fixture.First.Id, [], Guid.NewGuid()));
        // Even a context that previously loaded the admin must check the current role in the transaction.
        await database.Users.SingleAsync(user => user.Id == fixture.Admin.Id);
        await using (var change = fixture.Database.CreateContext())
            await change.Users.Where(user => user.Id == fixture.Admin.Id).ExecuteUpdateAsync(setters => setters.SetProperty(user => user.Role, "user"));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfGroupMembershipStore(database)
            .ReplaceMembersAsync(fixture.Admin.Id, fixture.First.Id, [], "stale-role", default));
        Assert.Single(await database.GroupMemberships.ToArrayAsync());
        Assert.Single(await database.AuditEvents.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task MissingGroupOrUserDoesNotPartiallyReplaceMembers()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.ReplaceAsync(fixture.First.Id, [fixture.Member.Id]);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.ReplaceAsync(Guid.NewGuid(), [fixture.Other.Id]));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.ReplaceAsync(fixture.First.Id, [fixture.Other.Id, Guid.NewGuid()]));
        await using var database = fixture.Database.CreateContext();
        Assert.Equal(fixture.Member.Id, (await database.GroupMemberships.SingleAsync()).UserId);
        Assert.Single(await database.AuditEvents.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task AuditFailureRollsBackRemovedAndAddedMemberships()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.ReplaceAsync(fixture.First.Id, [fixture.Member.Id]);
        await using var database = fixture.Database.CreateContext();
        await database.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_membership_audit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW."Action" = 'group.members_replaced' THEN RAISE EXCEPTION 'test audit failure'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER reject_membership_audit BEFORE INSERT ON audit_events
            FOR EACH ROW EXECUTE FUNCTION reject_membership_audit();
            """);
        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.ReplaceAsync(fixture.First.Id, [fixture.Other.Id]));
        Assert.Equal(fixture.Member.Id, (await database.GroupMemberships.SingleAsync()).UserId);
        Assert.Single(await database.AuditEvents.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task ConcurrentReplacementsHaveWholeSetsAndSequentialAudit()
    {
        await using var fixture = await Fixture.CreateAsync();
        await Task.WhenAll(fixture.ReplaceAsync(fixture.First.Id, [fixture.Member.Id]), fixture.ReplaceAsync(fixture.First.Id, [fixture.Other.Id]));
        await using var database = fixture.Database.CreateContext();
        var final = (await database.GroupMemberships.SingleAsync()).UserId;
        var audits = await database.AuditEvents.ToArrayAsync();
        Assert.Equal(2, audits.Length);
        var changes = audits.Select(entry => JsonDocument.Parse(entry.Changes!)).ToArray();
        try
        {
            var initial = Assert.Single(changes, change => change.RootElement.GetProperty("OldUsers").GetArrayLength() == 0);
            var last = Assert.Single(changes, change => change.RootElement.GetProperty("OldUsers").GetArrayLength() == 1);
            Assert.Equal(initial.RootElement.GetProperty("Users")[0].GetGuid(), last.RootElement.GetProperty("OldUsers")[0].GetGuid());
            Assert.Equal(final, last.RootElement.GetProperty("Users")[0].GetGuid());
        }
        finally { foreach (var change in changes) change.Dispose(); }
    }

    [PostgreSqlFact]
    public async Task RevocationUsesRemainingGroupsDirectGrantsAndOwnershipIndependently()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var database = fixture.Database.CreateContext();
        var source = await new KnowledgeSourceService(new EfKnowledgeSourceStore(database)).SaveAsync(
            fixture.Admin.Id, null, "source", "", true, [], [fixture.First.Id, fixture.Second.Id], "source", default);
        var agent = await new AgentConfigurationService(new EfAgentConfigurationStore(database)).SaveAsync(fixture.Admin.Id, null,
            PostgresAgentConfigurationTests.Request([], [fixture.First.Id, fixture.Second.Id], [source.Id]), "agent", default);
        var document = new Document { OwnerId = fixture.Admin.Id, RelativePath = "group.txt", ContentHash = new string('a', 64) };
        await new EfDocumentCatalogStore(database).RegisterAsync(fixture.Admin.Id, document, [], [fixture.First.Id, fixture.Second.Id], "document", default);
        var audit = new AuditEvent { Action = "test", EntityType = "group", EntityId = fixture.First.Id.ToString() };
        database.AuditEvents.Add(audit);
        database.AuditGroupAccess.AddRange(new AuditGroupAccess { AuditEventId = audit.Id, GroupId = fixture.First.Id },
            new AuditGroupAccess { AuditEventId = audit.Id, GroupId = fixture.Second.Id });
        await database.SaveChangesAsync();

        async Task AssertAccessAsync(bool expected)
        {
            // Reuse read stores across changes: access must not come from cached group membership.
            Assert.Equal(expected, await new EfAgentConfigurationStore(database).GetAvailableAsync(fixture.Member.Id, agent.AgentId, default) is not null);
            Assert.Equal(expected, await new EfKnowledgeSourceStore(database).CanManageAsync(fixture.Member.Id, source.Id, default));
            Assert.Equal(expected, (await new EfDocumentCatalogStore(database).ReadableAsync(fixture.Member.Id, default)).Any(item => item.Id == document.Id));
            Assert.Equal(expected, (await new EfAuditStore(database).ReadAssignedAsync(fixture.Member.Id, 0, 100, default)).Any(item => item.Id == audit.Id));
        }
        await AssertAccessAsync(false); // Role alone grants no resources.
        await fixture.ReplaceAsync(fixture.First.Id, [fixture.Member.Id]);
        await fixture.ReplaceAsync(fixture.Second.Id, [fixture.Member.Id]);
        await AssertAccessAsync(true);
        await fixture.ReplaceAsync(fixture.First.Id, []);
        await AssertAccessAsync(true);
        await fixture.ReplaceAsync(fixture.Second.Id, []);
        await AssertAccessAsync(false);

        database.AgentUserAccess.Add(new AgentUserAccess { AgentId = agent.AgentId, UserId = fixture.Member.Id });
        database.KnowledgeSourceUserAccess.Add(new KnowledgeSourceUserAccess { KnowledgeSourceId = source.Id, UserId = fixture.Member.Id });
        database.DocumentUserAccess.Add(new DocumentUserAccess { DocumentId = document.Id, UserId = fixture.Member.Id });
        database.AuditUserAccess.Add(new AuditUserAccess { AuditEventId = audit.Id, UserId = fixture.Member.Id });
        await database.SaveChangesAsync();
        await fixture.ReplaceAsync(fixture.First.Id, [fixture.Member.Id]);
        await fixture.ReplaceAsync(fixture.First.Id, []);
        await AssertAccessAsync(true); // Removing group membership cannot remove a direct grant.
        await database.DocumentUserAccess.Where(access => access.DocumentId == document.Id).ExecuteDeleteAsync();
        await new EfDocumentCatalogStore(database).SetOwnerAsync(fixture.Admin.Id, document.Id, fixture.Member.Id, "owner", default);
        Assert.Single(await new EfDocumentCatalogStore(database).ReadableAsync(fixture.Member.Id, default));
    }

    private sealed class Fixture(Database database) : IAsyncDisposable
    {
        public Database Database { get; } = database;
        public AppUser Admin { get; } = User("actor", "admin");
        public AppUser Member { get; } = User("member", "admin");
        public AppUser Other { get; } = User("other", "user");
        public AppGroup First { get; } = new() { Name = "first" };
        public AppGroup Second { get; } = new() { Name = "second" };
        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture(await Database.CreateAsync());
            try
            {
                await using var context = fixture.Database.CreateContext();
                await context.Database.MigrateAsync();
                context.Users.AddRange(fixture.Admin, fixture.Member, fixture.Other);
                context.Groups.AddRange(fixture.First, fixture.Second);
                await context.SaveChangesAsync();
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }
        public async Task<IReadOnlyList<Guid>> ReplaceAsync(Guid groupId, IReadOnlyCollection<Guid> members, Guid? actorId = null)
        {
            await using var context = Database.CreateContext();
            return await new GroupMembershipService(new EfGroupMembershipStore(context))
                .ReplaceMembersAsync(actorId ?? Admin.Id, groupId, members, "membership-test", default);
        }
        public ValueTask DisposeAsync() => Database.DisposeAsync();
        private static AppUser User(string name, string role) => new()
        { Username = name, NormalizedUsername = name.ToUpperInvariant(), PasswordHash = "PRIVATE_PASSWORD_HASH", Role = role };
    }
}
