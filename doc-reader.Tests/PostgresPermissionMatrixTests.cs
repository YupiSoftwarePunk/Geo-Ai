using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresPermissionMatrixTests
{
    // Expected decisions are explicit acceptance requirements, not calculated by production Permissions.
    [PostgreSqlFact]
    public Task UserMatrix() => VerifyRoleAsync("user", canUseAgent: true, canReadDocument: true, canManageSource: false, canReadAudit: false);

    [PostgreSqlFact]
    public Task DepartmentHeadMatrix() => VerifyRoleAsync("department_head", canUseAgent: true, canReadDocument: true, canManageSource: false, canReadAudit: false);

    [PostgreSqlFact]
    public Task KnowledgeAdministratorMatrix() => VerifyRoleAsync("knowledge_admin", canUseAgent: true, canReadDocument: true, canManageSource: true, canReadAudit: false);

    [PostgreSqlFact]
    public Task SystemAdministratorMatrix() => VerifyRoleAsync("admin", canUseAgent: true, canReadDocument: true, canManageSource: true, canReadAudit: true);

    [PostgreSqlFact]
    public Task AuditorMatrix() => VerifyRoleAsync("auditor", canUseAgent: false, canReadDocument: false, canManageSource: false, canReadAudit: true);

    private static async Task VerifyRoleAsync(string role, bool canUseAgent, bool canReadDocument, bool canManageSource, bool canReadAudit)
    {
        await using var fixture = await Fixture.CreateAsync(role);
        var subject = fixture.Subject.Id;
        var groups = new[] { fixture.First.Id, fixture.Second.Id };
        await fixture.AssertAccessAsync(subject, false, false, false, false);
        await fixture.SetMembershipAsync(fixture.First.Id, [subject]);
        await fixture.SetMembershipAsync(fixture.Second.Id, [subject]);
        await fixture.AssertAccessAsync(subject, false, false, false, false); // Membership is not a resource assignment.

        await fixture.AgentAccessAsync([], groups);
        await fixture.AssertAccessAsync(subject, canUseAgent, false, false, false);
        await fixture.SourceAccessAsync([], groups);
        await fixture.AssertAccessAsync(subject, canUseAgent, false, canManageSource, false); // Neither grant opens documents.
        await fixture.DocumentAccessAsync([], groups);
        await fixture.AuditAccessAsync([], groups);
        await fixture.AssertAccessAsync(subject, canUseAgent, canReadDocument, canManageSource, canReadAudit);
        await fixture.SetMembershipAsync(fixture.First.Id, []);
        await fixture.AssertAccessAsync(subject, canUseAgent, canReadDocument, canManageSource, canReadAudit);
        await fixture.SetMembershipAsync(fixture.Second.Id, []);
        await fixture.AssertAccessAsync(subject, false, false, false, false);

        await fixture.AgentAccessAsync([subject], groups);
        await fixture.SourceAccessAsync([subject], groups);
        await fixture.DocumentAccessAsync([subject], groups);
        await fixture.AuditAccessAsync([subject], groups);
        await fixture.SetMembershipAsync(fixture.First.Id, [subject]);
        await fixture.SetMembershipAsync(fixture.First.Id, []);
        await fixture.AssertAccessAsync(subject, canUseAgent, canReadDocument, canManageSource, canReadAudit); // Direct grants remain.
        await using (var context = fixture.Database.CreateContext())
        {
            var service = new KnowledgeSourceService(new EfKnowledgeSourceStore(context));
            if (canManageSource)
                await service.UpdateAsync(subject, fixture.Source.Id, "assigned update", "", true, "matrix-maintenance", default);
            else
            {
                await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.UpdateAsync(subject, fixture.Source.Id,
                    "denied update", "", true, "matrix-denied", default));
                Assert.False(await context.AuditEvents.AnyAsync(entry => entry.RequestId == "matrix-denied"));
            }
        }

        await fixture.AgentAccessAsync([], []);
        await fixture.SourceAccessAsync([], []);
        await fixture.DocumentAccessAsync([], []);
        await fixture.AuditAccessAsync([], []);
        await fixture.AssertAccessAsync(subject, false, false, false, false); // Previous authorship is not an assignment.
        await using (var context = fixture.Database.CreateContext())
        {
            var documents = new EfDocumentCatalogStore(context);
            await documents.SetOwnerAsync(fixture.Admin.Id, fixture.Document.Id, subject, "matrix-owner", default);
            if (role != "admin")
                await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => documents.ReplaceAccessAsync(subject, fixture.Document.Id,
                    [fixture.Coworker.Id], [], "owner-cannot-grant", default));
        }
        await fixture.AssertAccessAsync(subject, false, canReadDocument, false, false);
        await using (var context = fixture.Database.CreateContext())
            await new EfDocumentCatalogStore(context).SetEnabledAsync(fixture.Admin.Id, fixture.Document.Id, false, "matrix-disabled", default);
        await fixture.AssertAccessAsync(subject, false, false, false, false);
        await using (var context = fixture.Database.CreateContext())
            await new EfDocumentCatalogStore(context).SetEnabledAsync(fixture.Admin.Id, fixture.Document.Id, true, "matrix-enabled", default);
        await fixture.AssertAccessAsync(subject, false, canReadDocument, false, false);
    }

    [PostgreSqlFact]
    public async Task DepartmentAssignmentDoesNotOpenAnotherDepartmentOrCoworkerHistory()
    {
        await using var fixture = await Fixture.CreateAsync("department_head");
        await fixture.SetMembershipAsync(fixture.First.Id, [fixture.Subject.Id, fixture.Coworker.Id]);
        await fixture.AgentAccessAsync([], [fixture.First.Id]);
        await fixture.DocumentAccessAsync([], [fixture.First.Id]);
        await fixture.AssertAccessAsync(fixture.Subject.Id, true, true, false, false);
        await using var context = fixture.Database.CreateContext();
        var colleagueChat = new Chat { UserId = fixture.Coworker.Id, Title = "PRIVATE_COLLEAGUE_CHAT" };
        context.Chats.Add(colleagueChat);
        await context.SaveChangesAsync();
        // Only account/history paths are exercised; password verification and document IO are unused.
        var accounts = new AccountService(new EfAccountStore(context), new EfChatStore(context), null!,
            new CurrentUser(fixture.Subject.Id), PaginationOptions.Default, null!, SessionLifetimeOptions.Default, TimeProvider.System, doc_reader.Application.Options.LoginProtectionOptions.Default);
        Assert.Null(await accounts.GetChatsAsync(fixture.Coworker.Id, new ListPageRequest(), default));
        Assert.Null(await accounts.GetMessagesAsync(fixture.Coworker.Id, colleagueChat.Id, new MessagePageRequest(), default));
        Assert.Null(await new EfChatStore(context).GetMessagesAsync(fixture.Subject.Id, colleagueChat.Id, null, 10, default));
    }

    [PostgreSqlFact]
    public async Task MissingIdentityAndEmptyIdentityHaveNoResourceAccess()
    {
        await using var fixture = await Fixture.CreateAsync("admin");
        await fixture.AgentAccessAsync([fixture.Subject.Id], []);
        await fixture.SourceAccessAsync([fixture.Subject.Id], []);
        await fixture.DocumentAccessAsync([fixture.Subject.Id], []);
        await fixture.AuditAccessAsync([fixture.Subject.Id], []);
        foreach (var id in new[] { Guid.Empty, Guid.NewGuid() })
        {
            await fixture.AssertAccessAsync(id, false, false, false, false);
            await using var context = fixture.Database.CreateContext();
            var service = new KnowledgeSourceService(new EfKnowledgeSourceStore(context));
            if (id == Guid.Empty)
                await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(id, fixture.Source.Id, "denied", "", true, "missing-identity", default));
            else
                await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.UpdateAsync(id, fixture.Source.Id, "denied", "", true, "missing-identity", default));
        }
    }

    [PostgreSqlFact]
    public async Task FailedAuditAssignmentAuditDoesNotRevokeExistingReaders()
    {
        await using var fixture = await Fixture.CreateAsync("auditor");
        await fixture.AuditAccessAsync([fixture.Subject.Id], []);
        await using (var context = fixture.Database.CreateContext())
            await context.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_audit_assignment() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."Action" = 'audit.access_replaced' THEN RAISE EXCEPTION 'test audit failure'; END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER reject_audit_assignment BEFORE INSERT ON audit_events
                FOR EACH ROW EXECUTE FUNCTION reject_audit_assignment();
                """);
        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.AuditAccessAsync([], []));
        await fixture.AssertAccessAsync(fixture.Subject.Id, false, false, false, true);
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(1, await check.AuditEvents.CountAsync(entry => entry.Action == "audit.access_replaced"));
    }

    private sealed class CurrentUser(Guid userId) : ICurrentUser
    {
        public Guid UserId => userId;
        public Guid SessionId => Guid.Empty;
    }

    private sealed class Fixture(Database database, string role) : IAsyncDisposable
    {
        public Database Database { get; } = database;
        public AppUser Admin { get; } = User("matrix-admin", "admin");
        public AppUser Subject { get; } = User("matrix-subject", role);
        public AppUser Coworker { get; } = User("matrix-colleague", "user");
        public AppGroup First { get; } = new() { Name = "department-a" };
        public AppGroup Second { get; } = new() { Name = "additional-assignment" };
        public AppGroup ForeignGroup { get; } = new() { Name = "department-b" };
        public KnowledgeSource Source { get; private set; } = null!;
        public AgentVersion Agent { get; private set; } = null!;
        public Document Document { get; private set; } = null!;
        public AuditEvent Event { get; } = new() { Action = "matrix.event", EntityId = "primary" };
        public KnowledgeSource ForeignSource { get; private set; } = null!;
        public AgentVersion ForeignAgent { get; private set; } = null!;
        public Document ForeignDocument { get; private set; } = null!;
        public AuditEvent ForeignEvent { get; } = new() { Action = "matrix.event", EntityId = "foreign" };

        public static async Task<Fixture> CreateAsync(string role)
        {
            var fixture = new Fixture(await Database.CreateAsync(), role);
            try
            {
                await using var context = fixture.Database.CreateContext();
                await context.Database.MigrateAsync();
                context.Users.AddRange(fixture.Admin, fixture.Subject, fixture.Coworker);
                context.Groups.AddRange(fixture.First, fixture.Second, fixture.ForeignGroup);
                context.GroupMemberships.Add(new GroupMembership { GroupId = fixture.ForeignGroup.Id, UserId = fixture.Coworker.Id });
                await context.SaveChangesAsync();
                var sources = new KnowledgeSourceService(new EfKnowledgeSourceStore(context));
                fixture.Source = await sources.SaveAsync(fixture.Admin.Id, null, "primary", "", true, [], [], "matrix-source", default);
                fixture.ForeignSource = await sources.SaveAsync(fixture.Admin.Id, null, "foreign", "", true, [], [fixture.ForeignGroup.Id], "matrix-foreign", default);
                var agents = new AgentConfigurationService(new EfAgentConfigurationStore(context));
                fixture.Agent = await agents.SaveAsync(fixture.Admin.Id, null,
                    PostgresAgentConfigurationTests.Request([], [], [fixture.Source.Id]), "matrix-agent", default);
                fixture.ForeignAgent = await agents.SaveAsync(fixture.Admin.Id, null,
                    PostgresAgentConfigurationTests.Request([], [fixture.ForeignGroup.Id], [fixture.ForeignSource.Id]), "matrix-foreign", default);
                fixture.Document = MakeDocument(fixture.Admin.Id, fixture.Source.Id, "primary.txt", []);
                fixture.ForeignDocument = MakeDocument(fixture.Coworker.Id, fixture.ForeignSource.Id, "foreign.txt", [fixture.ForeignGroup.Id]);
                context.Documents.AddRange(fixture.Document, fixture.ForeignDocument);
                // The role/ACL matrix exercises explicitly common resources; private boundaries have dedicated tests.
                context.DepartmentSharedAgents.Add(new DepartmentSharedAgent { AgentId = fixture.Agent.AgentId });
                context.DepartmentSharedSources.Add(new DepartmentSharedSource { KnowledgeSourceId = fixture.Source.Id });
                context.DepartmentSharedDocuments.Add(new DepartmentSharedDocument { DocumentId = fixture.Document.Id });
                context.AuditEvents.AddRange(fixture.Event, fixture.ForeignEvent);
                context.AuditGroupAccess.Add(new AuditGroupAccess { AuditEventId = fixture.ForeignEvent.Id, GroupId = fixture.ForeignGroup.Id });
                await context.SaveChangesAsync();
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }

        public async Task AssertAccessAsync(Guid subject, bool agent, bool document, bool source, bool audit)
        {
            await using var context = Database.CreateContext();
            var agents = new EfAgentConfigurationStore(context);
            Assert.Equal(agent, await agents.GetAvailableAsync(subject, Agent.AgentId, default) is not null);
            Assert.Null(await agents.GetAvailableAsync(subject, ForeignAgent.AgentId, default));
            var created = await new EfAgentChatStore(context).CreateAsync(subject, Agent.AgentId, "matrix probe", default);
            Assert.Equal(agent, created is not null);
            var documents = new EfDocumentCatalogStore(context);
            Assert.Equal(document ? new[] { Document.Id } : [], (await documents.ReadableAsync(subject, default)).Select(item => item.Id).ToArray());
            if (document)
                Assert.NotEmpty(await documents.ReadFragmentsAsync(subject, Document.Id, default));
            else
                await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => documents.ReadFragmentsAsync(subject, Document.Id, default));
            var sources = new EfKnowledgeSourceStore(context);
            Assert.Equal(source, await sources.CanManageAsync(subject, Source.Id, default));
            Assert.False(await sources.CanManageAsync(subject, ForeignSource.Id, default));
            Assert.Equal(audit ? new[] { Event.Id } : [], (await new EfAuditStore(context).ReadAssignedAsync(subject, 0, 100, default)).Select(item => item.Id).ToArray());
        }

        public async Task SetMembershipAsync(Guid group, Guid[] users)
        {
            await using var context = Database.CreateContext();
            await new GroupMembershipService(new EfGroupMembershipStore(context)).ReplaceMembersAsync(Admin.Id, group, users, "matrix-members", default);
        }
        public async Task AgentAccessAsync(Guid[] users, Guid[] groups)
        {
            await using var context = Database.CreateContext();
            await new AgentConfigurationService(new EfAgentConfigurationStore(context)).ReplaceAccessAsync(Admin.Id, Agent.AgentId, users, groups, "matrix-agent-acl", default);
        }
        public async Task SourceAccessAsync(Guid[] users, Guid[] groups)
        {
            await using var context = Database.CreateContext();
            await new KnowledgeSourceService(new EfKnowledgeSourceStore(context)).ReplaceAccessAsync(Admin.Id, Source.Id, users, groups, "matrix-source-acl", default);
        }
        public async Task DocumentAccessAsync(Guid[] users, Guid[] groups)
        {
            await using var context = Database.CreateContext();
            await new EfDocumentCatalogStore(context).ReplaceAccessAsync(Admin.Id, Document.Id, users, groups, "matrix-document-acl", default);
        }
        public async Task AuditAccessAsync(Guid[] users, Guid[] groups)
        {
            await using var context = Database.CreateContext();
            await new EfAuditStore(context).ReplaceAccessAsync(Admin.Id, Event.Id, users, groups, "matrix-audit-acl", default);
        }
        private static Document MakeDocument(Guid owner, Guid source, string path, Guid[] groups)
        {
            var hash = new string('a', 64); var key = new string('b', 64);
            return new Document
            {
                OwnerId = owner,
                RelativePath = path,
                ContentHash = hash,
                ExtractionKey = key,
                Groups = groups.Select(id => new DocumentGroupAccess { GroupId = id }).ToList(),
                KnowledgeSources = [new DocumentKnowledgeSource { KnowledgeSourceId = source }],
                Fragments = [new DocumentFragment { Id = Guid.NewGuid(), Ordinal = 0, Text = "PRIVATE_MATRIX_CONTENT", ContentHash = hash, ExtractionKey = key }]
            };
        }
        private static AppUser User(string name, string role) => new()
        { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role, PasswordHash = "PRIVATE_MATRIX_HASH" };
        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}
