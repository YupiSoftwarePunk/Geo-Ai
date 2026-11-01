using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresAccessAssignmentTests
{
    [PostgreSqlFact]
    public async Task AgentAccessCreatesVersionWithoutChangingConfigurationOrOpeningDocuments()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var database = fixture.Database.CreateContext();
        var service = new AgentConfigurationService(new EfAgentConfigurationStore(database));
        var updated = await service.ReplaceAccessAsync(fixture.Admin.Id, fixture.Agent.AgentId,
            [fixture.Manager.Id, fixture.Manager.Id], [fixture.Group.Id, fixture.Group.Id], "agent-acl", default);
        Assert.Equal(2, updated.Number);
        Assert.Equal(fixture.Agent.Name, updated.Name);
        Assert.Equal(fixture.Agent.Description, updated.Description);
        Assert.Equal(fixture.Agent.Status, updated.Status);
        Assert.Equal(fixture.Agent.SystemInstructions, updated.SystemInstructions);
        Assert.Equal(fixture.Agent.Model, updated.Model);
        Assert.Equal(fixture.Agent.ContextTokens, updated.ContextTokens);
        Assert.Equal(fixture.Agent.Temperature, updated.Temperature);
        Assert.Equal(fixture.Agent.MaxOutputTokens, updated.MaxOutputTokens);
        Assert.Equal(fixture.Agent.AllowedTools, updated.AllowedTools);
        Assert.Equal(fixture.Agent.ResponseFormat, updated.ResponseFormat);
        Assert.Equal(fixture.Source.Id, Assert.Single(updated.KnowledgeSources).KnowledgeSourceId);
        Assert.Single(updated.UserIds); Assert.Single(updated.GroupIds);
        Assert.NotNull(await new EfAgentConfigurationStore(database).GetAvailableAsync(fixture.Manager.Id, updated.AgentId, default));
        Assert.Empty(await new EfDocumentCatalogStore(database).ReadableAsync(fixture.Manager.Id, default));
        Assert.Null(await new EfAgentConfigurationStore(database).GetAvailableAsync(fixture.Reader.Id, updated.AgentId, default));
        var first = await database.AgentVersions.AsNoTracking().SingleAsync(version => version.Id == fixture.Agent.Id);
        Assert.Equal(new[] { fixture.Reader.Id }, first.UserIds);
        await service.ReplaceAccessAsync(fixture.Admin.Id, updated.AgentId, [], [], "clear-agent", default);
        Assert.Null(await new EfAgentConfigurationStore(database).GetAvailableAsync(fixture.Manager.Id, updated.AgentId, default));
        Assert.Empty(await database.AgentUserAccess.ToArrayAsync());
        Assert.Empty(await database.AgentGroupAccess.ToArrayAsync());
        var audit = await database.AuditEvents.SingleAsync(entry => entry.RequestId == "agent-acl");
        Assert.Equal("agent.access_replaced", audit.Action);
        Assert.Contains(fixture.Reader.Id.ToString(), audit.Changes!);
        Assert.DoesNotContain("PRIVATE", audit.Changes!);
    }

    [PostgreSqlFact]
    public async Task SourceMaintenanceRequiresAssignmentAndCannotChangeResourceAccess()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var database = fixture.Database.CreateContext();
        var sources = new KnowledgeSourceService(new EfKnowledgeSourceStore(database));
        var updated = await sources.UpdateAsync(fixture.Manager.Id, fixture.Source.Id, " renamed ", "new description", false, "maintain", default);
        Assert.Equal("renamed", updated.Name);
        Assert.False(updated.IsEnabled);
        Assert.Equal(2, updated.ChangeVersion);
        Assert.Equal(fixture.Manager.Id, updated.UpdatedByUserId);
        Assert.Single(await database.KnowledgeSourceUserAccess.ToArrayAsync());
        Assert.Empty(await database.KnowledgeSourceGroupAccess.ToArrayAsync());
        Assert.Equal(fixture.Reader.Id, (await database.AgentUserAccess.SingleAsync()).UserId);
        Assert.Equal(fixture.Reader.Id, (await database.DocumentUserAccess.SingleAsync()).UserId);
        Assert.Empty(await new EfDocumentCatalogStore(database).ReadableAsync(fixture.Manager.Id, default));
        Assert.Null(await new EfAgentConfigurationStore(database).GetAvailableAsync(fixture.Manager.Id, fixture.Agent.AgentId, default));
        await sources.UpdateAsync(fixture.Manager.Id, fixture.Source.Id, "renamed", "new description", true, "enable", default);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => sources.UpdateAsync(fixture.Manager.Id, fixture.ForeignSource.Id, "hack", "", true, "denied", default));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => sources.UpdateAsync(fixture.Admin.Id, fixture.Source.Id, "unassigned-admin", "", true, "denied", default));
        await sources.ReplaceAccessAsync(fixture.Admin.Id, fixture.Source.Id, [fixture.Admin.Id], [], "assign-admin", default);
        await sources.UpdateAsync(fixture.Admin.Id, fixture.Source.Id, "admin update", "", true, "admin-maintain", default);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => sources.UpdateAsync(fixture.Manager.Id, fixture.Source.Id, "revoked", "", true, "denied", default));
    }

    [PostgreSqlFact]
    public async Task NoNonAdministratorCanChangeAnyAclOrUseFullSourceSaveToEscalate()
    {
        await using var fixture = await Fixture.CreateAsync();
        foreach (var user in new[] { fixture.Reader, fixture.Head, fixture.Manager, fixture.Auditor })
        {
            await using var database = fixture.Database.CreateContext();
            var agents = new AgentConfigurationService(new EfAgentConfigurationStore(database));
            var sources = new KnowledgeSourceService(new EfKnowledgeSourceStore(database));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => agents.ReplaceAccessAsync(user.Id, fixture.Agent.AgentId, [user.Id], [], "deny", default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => sources.ReplaceAccessAsync(user.Id, fixture.Source.Id, [user.Id], [], "deny", default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => sources.SaveAsync(user.Id, fixture.Source.Id, "hack", "", true, [user.Id], [], "deny", default));
            var documents = new EfDocumentCatalogStore(database);
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => documents.ReplaceAccessAsync(user.Id, fixture.Document.Id, [user.Id], [], "deny", default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => documents.SetOwnerAsync(user.Id, fixture.Document.Id, user.Id, "deny", default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => documents.ReplaceSourcesAsync(user.Id, fixture.Document.Id, [fixture.ForeignSource.Id], "deny", default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfAuditStore(database).ReplaceAccessAsync(user.Id, fixture.Event.Id, [user.Id], [], "deny", default));
        }
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(3, await check.AuditEvents.CountAsync()); // Two sources and one agent created by admin.
        Assert.Equal(fixture.Reader.Id, (await check.DocumentUserAccess.SingleAsync()).UserId);
        Assert.Equal(fixture.Manager.Id, (await check.KnowledgeSourceUserAccess.SingleAsync()).UserId);
        Assert.Single(await check.AgentVersions.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task DocumentAclCanBeReplacedInOneContextAndEmptyAclKeepsOwnerOnly()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var database = fixture.Database.CreateContext();
        await database.Documents.Include(item => item.Users).Include(item => item.Groups).SingleAsync();
        var documents = new EfDocumentCatalogStore(database);
        await documents.ReplaceAccessAsync(fixture.Admin.Id, fixture.Document.Id, [fixture.Reader.Id, fixture.Reader.Id], [fixture.Group.Id, fixture.Group.Id], "document-acl", default);
        Assert.Single(await database.DocumentUserAccess.ToArrayAsync());
        Assert.Single(await database.DocumentGroupAccess.ToArrayAsync());
        await documents.ReplaceAccessAsync(fixture.Admin.Id, fixture.Document.Id, [], [], "clear-document", default);
        Assert.Empty(await documents.ReadableAsync(fixture.Reader.Id, default));
        Assert.Single(await documents.ReadableAsync(fixture.Admin.Id, default)); // Owner, not a blanket admin grant.
        Assert.True(await new EfKnowledgeSourceStore(database).CanManageAsync(fixture.Manager.Id, fixture.Source.Id, default));
        Assert.NotNull(await new EfAgentConfigurationStore(database).GetAvailableAsync(fixture.Reader.Id, fixture.Agent.AgentId, default));
    }

    [PostgreSqlFact]
    public async Task InvalidReferencesRollBackAllKindsOfAssignments()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using (var database = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<DbUpdateException>(() => new AgentConfigurationService(new EfAgentConfigurationStore(database))
                .ReplaceAccessAsync(fixture.Admin.Id, fixture.Agent.AgentId, [], [Guid.NewGuid()], "bad-agent", default));
        await using (var database = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<DbUpdateException>(() => new KnowledgeSourceService(new EfKnowledgeSourceStore(database))
                .ReplaceAccessAsync(fixture.Admin.Id, fixture.Source.Id, [Guid.NewGuid()], [], "bad-source", default));
        await using (var database = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<DbUpdateException>(() => new EfDocumentCatalogStore(database)
                .ReplaceAccessAsync(fixture.Admin.Id, fixture.Document.Id, [], [Guid.NewGuid()], "bad-document", default));
        await using var check = fixture.Database.CreateContext();
        Assert.Single(await check.AgentVersions.ToArrayAsync());
        Assert.Equal(1, (await check.KnowledgeSources.SingleAsync(source => source.Id == fixture.Source.Id)).ChangeVersion);
        Assert.Equal(1, (await check.Documents.SingleAsync()).AccessVersion);
        Assert.Equal(fixture.Reader.Id, (await check.AgentUserAccess.SingleAsync()).UserId);
        Assert.Equal(fixture.Reader.Id, (await check.DocumentUserAccess.SingleAsync()).UserId);
        Assert.Equal(fixture.Manager.Id, (await check.KnowledgeSourceUserAccess.SingleAsync()).UserId);
        Assert.Equal(3, await check.AuditEvents.CountAsync());
    }

    [PostgreSqlFact]
    public async Task AuditFailureRollsBackMaintenanceAndEveryAclChange()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using (var database = fixture.Database.CreateContext())
            await database.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_access_audit() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'test audit failure'; END $$;
                CREATE TRIGGER reject_access_audit BEFORE INSERT ON audit_events
                FOR EACH ROW EXECUTE FUNCTION reject_access_audit();
                """);
        await using (var database = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<DbUpdateException>(() => new KnowledgeSourceService(new EfKnowledgeSourceStore(database))
                .UpdateAsync(fixture.Manager.Id, fixture.Source.Id, "bad edit", "", false, "rollback", default));
        await using (var database = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<DbUpdateException>(() => new KnowledgeSourceService(new EfKnowledgeSourceStore(database))
                .ReplaceAccessAsync(fixture.Admin.Id, fixture.Source.Id, [], [], "rollback", default));
        await using (var database = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<DbUpdateException>(() => new AgentConfigurationService(new EfAgentConfigurationStore(database))
                .ReplaceAccessAsync(fixture.Admin.Id, fixture.Agent.AgentId, [], [], "rollback", default));
        await using (var database = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<DbUpdateException>(() => new EfDocumentCatalogStore(database)
                .ReplaceAccessAsync(fixture.Admin.Id, fixture.Document.Id, [], [], "rollback", default));
        await using var check = fixture.Database.CreateContext();
        var source = await check.KnowledgeSources.SingleAsync(item => item.Id == fixture.Source.Id);
        Assert.Equal("source", source.Name); Assert.True(source.IsEnabled); Assert.Equal(1, source.ChangeVersion);
        Assert.Single(await check.AgentVersions.ToArrayAsync());
        Assert.Single(await check.AgentUserAccess.ToArrayAsync());
        Assert.Single(await check.DocumentUserAccess.ToArrayAsync());
        Assert.Single(await check.KnowledgeSourceUserAccess.ToArrayAsync());
        Assert.Equal(3, await check.AuditEvents.CountAsync());
    }

    [PostgreSqlFact]
    public async Task GroupAssignmentAllowsMaintenanceButItsRevocationOrRoleChangeDeniesIt()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SourceAccessAsync([], [fixture.Group.Id]);
        await using var database = fixture.Database.CreateContext();
        var service = new KnowledgeSourceService(new EfKnowledgeSourceStore(database));
        await service.UpdateAsync(fixture.Manager.Id, fixture.Source.Id, "via group", "", true, "group-update", default);
        await new GroupMembershipService(new EfGroupMembershipStore(database)).ReplaceMembersAsync(fixture.Admin.Id, fixture.Group.Id, [], "leave", default);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.UpdateAsync(fixture.Manager.Id, fixture.Source.Id, "revoked", "", true, "deny", default));
        await fixture.SourceAccessAsync([fixture.Manager.Id], []);
        await new UserRoleService(new EfUserRoleStore(database)).ChangeRoleAsync(fixture.Admin.Id, fixture.Manager.Id, "user", "role", default);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.UpdateAsync(fixture.Manager.Id, fixture.Source.Id, "wrong-role", "", true, "deny", default));
    }

    [PostgreSqlFact]
    public async Task InFlightMaintenanceCommitsBeforeAccessRevocationAndNextCommandIsDenied()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pause = new PauseSave();
        await using var maintenance = fixture.Context(pause);
        var update = new KnowledgeSourceService(new EfKnowledgeSourceStore(maintenance))
            .UpdateAsync(fixture.Manager.Id, fixture.Source.Id, "committed", "", true, "update-first", deadline.Token);
        try
        {
            await pause.Reached.Task.WaitAsync(deadline.Token);
            var revoke = fixture.SourceAccessAsync([], [], deadline.Token);
            pause.Resume.TrySetResult();
            await Task.WhenAll(update, revoke);
        }
        finally { pause.Resume.TrySetResult(); }
        await using var check = fixture.Database.CreateContext();
        Assert.Equal("committed", (await check.KnowledgeSources.SingleAsync(source => source.Id == fixture.Source.Id)).Name);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new KnowledgeSourceService(new EfKnowledgeSourceStore(check))
            .UpdateAsync(fixture.Manager.Id, fixture.Source.Id, "denied", "", true, "next", default));
    }

    [PostgreSqlFact]
    public async Task AccessRevokedBeforeMaintenanceCommitPreventsTheWrite()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pause = new PauseSave();
        await using var revocation = fixture.Context(pause);
        var revoke = new KnowledgeSourceService(new EfKnowledgeSourceStore(revocation))
            .ReplaceAccessAsync(fixture.Admin.Id, fixture.Source.Id, [], [], "revoke-first", deadline.Token);
        await using var maintenance = fixture.Database.CreateContext();
        try
        {
            await pause.Reached.Task.WaitAsync(deadline.Token);
            var update = new KnowledgeSourceService(new EfKnowledgeSourceStore(maintenance))
                .UpdateAsync(fixture.Manager.Id, fixture.Source.Id, "denied", "", true, "denied", deadline.Token);
            pause.Resume.TrySetResult();
            await revoke;
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => update);
        }
        finally { pause.Resume.TrySetResult(); }
        await using var check = fixture.Database.CreateContext();
        Assert.Equal("source", (await check.KnowledgeSources.SingleAsync(source => source.Id == fixture.Source.Id)).Name);
        Assert.False(await check.AuditEvents.AnyAsync(entry => entry.RequestId == "denied"));
    }

    [PostgreSqlFact]
    public async Task ConcurrentMembershipRevocationCannotAuthorizeMaintenanceFromOldSnapshot()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SourceAccessAsync([], [fixture.Group.Id]);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pause = new PauseSave();
        await using var members = fixture.Context(pause);
        var revoke = new GroupMembershipService(new EfGroupMembershipStore(members))
            .ReplaceMembersAsync(fixture.Admin.Id, fixture.Group.Id, [], "leave-first", deadline.Token);
        await using var maintenance = fixture.Database.CreateContext();
        try
        {
            await pause.Reached.Task.WaitAsync(deadline.Token);
            var update = new KnowledgeSourceService(new EfKnowledgeSourceStore(maintenance))
                .UpdateAsync(fixture.Manager.Id, fixture.Source.Id, "denied", "", true, "denied", deadline.Token);
            pause.Resume.TrySetResult();
            await revoke;
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => update);
        }
        finally { pause.Resume.TrySetResult(); }
    }

    [PostgreSqlFact]
    public async Task QueueCommandCannotOutliveItsSourceAssignment()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pause = new PauseSave();
        await using var queue = fixture.Context(pause);
        var enqueue = new ProcessingJobService(new EfProcessingJobStore(queue))
            .EnqueueAsync(fixture.Manager.Id, fixture.Document.Id, fixture.Source.Id, null, "enqueue-first", deadline.Token);
        try
        {
            await pause.Reached.Task.WaitAsync(deadline.Token);
            var revoke = fixture.SourceAccessAsync([], [], deadline.Token);
            pause.Resume.TrySetResult();
            await Task.WhenAll(enqueue, revoke);
        }
        finally { pause.Resume.TrySetResult(); }
        await using var check = fixture.Database.CreateContext();
        Assert.Null(await new EfProcessingJobStore(check).ClaimNextAsync(default));
        Assert.Equal(ProcessingFailure.AccessRevoked, (await check.ProcessingJobs.AsNoTracking().SingleAsync()).Failure);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new ProcessingJobService(new EfProcessingJobStore(check))
            .EnqueueAsync(fixture.Manager.Id, fixture.Document.Id, fixture.Source.Id, null, "enqueue-denied", default));
    }

    private sealed class PauseSave : SaveChangesInterceptor
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Reached.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    private sealed class Fixture(Database database) : IAsyncDisposable
    {
        public Database Database { get; } = database;
        public AppUser Admin { get; } = User("actor", "admin");
        public AppUser Manager { get; } = User("manager", "knowledge_admin");
        public AppUser Reader { get; } = User("reader", "user");
        public AppUser Head { get; } = User("head", "department_head");
        public AppUser Auditor { get; } = User("auditor", "auditor");
        public AppGroup Group { get; } = new() { Name = "managers" };
        public KnowledgeSource Source { get; private set; } = null!;
        public KnowledgeSource ForeignSource { get; private set; } = null!;
        public AgentVersion Agent { get; private set; } = null!;
        public Document Document { get; private set; } = null!;
        public AuditEvent Event { get; } = new() { Action = "test", EntityType = "test", EntityId = "test" };
        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture(await Database.CreateAsync());
            try
            {
                await using var context = fixture.Database.CreateContext();
                await context.Database.MigrateAsync();
                context.Users.AddRange(fixture.Admin, fixture.Manager, fixture.Reader, fixture.Head, fixture.Auditor);
                context.Groups.Add(fixture.Group);
                context.GroupMemberships.Add(new GroupMembership { GroupId = fixture.Group.Id, UserId = fixture.Manager.Id });
                await context.SaveChangesAsync();
                var sources = new KnowledgeSourceService(new EfKnowledgeSourceStore(context));
                fixture.Source = await sources.SaveAsync(fixture.Admin.Id, null, "source", "description", true, [fixture.Manager.Id], [], "source", default);
                fixture.ForeignSource = await sources.SaveAsync(fixture.Admin.Id, null, "foreign", "", true, [], [], "foreign", default);
                fixture.Agent = await new AgentConfigurationService(new EfAgentConfigurationStore(context)).SaveAsync(fixture.Admin.Id, null,
                    PostgresAgentConfigurationTests.Request([fixture.Reader.Id], [], [fixture.Source.Id]), "agent", default);
                var hash = new string('a', 64); var key = new string('b', 64);
                fixture.Document = new Document
                {
                    OwnerId = fixture.Admin.Id,
                    RelativePath = "assigned.txt",
                    ContentHash = hash,
                    ExtractionKey = key,
                    Users = [new DocumentUserAccess { UserId = fixture.Reader.Id }],
                    KnowledgeSources = [new DocumentKnowledgeSource { KnowledgeSourceId = fixture.Source.Id }],
                    Fragments = [new DocumentFragment { Id = Guid.NewGuid(), Ordinal = 0, Text = "PRIVATE_CONTENT", ContentHash = hash, ExtractionKey = key }]
                };
                context.Documents.Add(fixture.Document);
                // Use an existing audit event for denied audit-ACL commands, without an extra setup event.
                fixture.Event.Id = (await context.AuditEvents.FirstAsync()).Id;
                await context.SaveChangesAsync();
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }
        public ChatDbContext Context(IInterceptor interceptor) => new(new DbContextOptionsBuilder<ChatDbContext>()
            .UseNpgsql(Database.ConnectionString).AddInterceptors(interceptor).Options);
        public async Task SourceAccessAsync(Guid[] users, Guid[] groups, CancellationToken token = default)
        {
            await using var context = Database.CreateContext();
            await new KnowledgeSourceService(new EfKnowledgeSourceStore(context)).ReplaceAccessAsync(Admin.Id, Source.Id, users, groups, "source-acl", token);
        }
        public ValueTask DisposeAsync() => Database.DisposeAsync();
        private static AppUser User(string name, string role) => new()
        { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role, PasswordHash = "PRIVATE_PASSWORD_HASH" };
    }
}
