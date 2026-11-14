using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDepartmentTests
{
    private const string Previous = "20261028120610_ProcessingJobsAndAuditAccess";

    [PostgreSqlFact]
    public async Task HttpRevocationClosesRagOnNextRequestWithoutDisablingOrdinaryChat()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.UserDepartmentsAsync([fixture.First.Id]);
        await fixture.ScopeAllAsync(false, [fixture.First.Id]);
        await using var head = await fixture.HostAsync();
        await using var admin = await fixture.HostAsync();
        await LoginAsync(head, fixture.Head);
        await LoginAsync(admin, fixture.Admin);
        using var allowed = await head.SendAsync(HttpMethod.Post, "/query", """{"prompt":"test","useDocuments":true}""");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(1, head.Generator.Calls);
        using var revoked = await admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{fixture.Head.Id}/departments", """{"departmentIds":[]}""");
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        using var stillLoggedIn = await head.SendAsync(HttpMethod.Get, "/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, stillLoggedIn.StatusCode);
        using var denied = await head.SendAsync(HttpMethod.Post, "/query", """{"prompt":"test","useDocuments":true}""");
        await ErrorAsync(head, denied, 403, "access_denied");
        Assert.Equal(1, head.Generator.Calls); // No denied text reaches the generator.
        using var ordinary = await head.SendAsync(HttpMethod.Post, "/query", """{"prompt":"test","useDocuments":false}""");
        Assert.Equal(HttpStatusCode.OK, ordinary.StatusCode);
    }

    [PostgreSqlFact]
    public async Task ConcurrentScopeReplacementsNeverMixSharedAndPrivateState()
    {
        await using var fixture = await Fixture.CreateAsync();
        await Task.WhenAll(fixture.ScopeAsync(DepartmentResource.Document, fixture.Document.Id, true, []),
            fixture.ScopeAsync(DepartmentResource.Document, fixture.Document.Id, false, [fixture.First.Id]));
        await using var context = fixture.Database.CreateContext();
        var scope = await fixture.Service(context).GetScopeAsync(fixture.Admin.Id, DepartmentResource.Document, fixture.Document.Id, default);
        Assert.True(scope.IsSharedAcrossDepartments ? scope.DepartmentIds.Count == 0 : scope.DepartmentIds.SequenceEqual([fixture.First.Id]));
        Assert.Equal(3, (await context.Documents.SingleAsync()).AccessVersion);
        Assert.Equal(2, await context.AuditEvents.CountAsync(entry => entry.Action == "document.department_scope_replaced"));
    }

    [PostgreSqlFact]
    public async Task ForeignDepartmentsCannotBeBypassedByDirectGroupOrOwnerAccess()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.UserDepartmentsAsync([fixture.First.Id, fixture.Second.Id]);
        await fixture.ScopeAllAsync(false, [fixture.Foreign.Id]);
        await fixture.AssertHeadAsync(false);
        await using (var context = fixture.Database.CreateContext())
            await new EfDocumentCatalogStore(context).SetOwnerAsync(fixture.Admin.Id, fixture.Document.Id, fixture.Head.Id, "owner", default);
        await fixture.AssertHeadAsync(false); // Ownership also stays within the private department boundary.
        await fixture.UserDepartmentsAsync([fixture.First.Id, fixture.Foreign.Id]);
        await fixture.AssertHeadAsync(true);
        await using (var context = fixture.Database.CreateContext())
        {
            var reader = new CountingReader();
            var library = new FileDocumentLibrary(new EfDocumentCatalogStore(context), reader, new CurrentUser(fixture.Head.Id));
            var loaded = await library.LoadAsync(default);
            Assert.Equal(1, reader.Reads);
            await fixture.UserDepartmentsAsync([fixture.First.Id, fixture.Second.Id]);
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => library.ValidateAsync(loaded, default));
            var message = new ChatMessage { DocumentAccessTracked = true, DocumentReferences = [new MessageDocumentReference { DocumentId = fixture.Document.Id }] };
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => library.EnsureHistoryReadableAsync([message], default));
            Assert.Empty(await library.FilterHistoryAsync([message], default));
        }
    }

    [PostgreSqlFact]
    public async Task SharedScopeStillRequiresAclAndSourceBoundaryAndCanBeRevoked()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.UserDepartmentsAsync([]);
        await fixture.ScopeAllAsync(true, []);
        await fixture.AssertHeadAsync(true);
        await using (var context = fixture.Database.CreateContext())
        {
            await new AgentConfigurationService(new EfAgentConfigurationStore(context)).ReplaceAccessAsync(fixture.Admin.Id, fixture.Agent.AgentId, [], [], "clear-agent", default);
            await new EfDocumentCatalogStore(context).ReplaceAccessAsync(fixture.Admin.Id, fixture.Document.Id, [], [], "clear-document", default);
        }
        await fixture.AssertHeadAsync(false);
        await fixture.GrantHeadAsync();
        await fixture.AssertHeadAsync(true);
        await fixture.ScopeAsync(DepartmentResource.KnowledgeSource, fixture.Source.Id, false, [fixture.Foreign.Id]);
        await using (var context = fixture.Database.CreateContext())
        {
            Assert.NotNull(await new EfAgentConfigurationStore(context).GetAvailableAsync(fixture.Head.Id, fixture.Agent.AgentId, default));
            Assert.Empty(await new EfDocumentCatalogStore(context).ReadableAsync(fixture.Head.Id, default));
        }
        await fixture.ScopeAllAsync(false, [fixture.First.Id]);
        await fixture.AssertHeadAsync(false);
        await fixture.UserDepartmentsAsync([fixture.First.Id]);
        await fixture.AssertHeadAsync(true);
        // A matching department alone must not replace the ACL.
        await using (var context = fixture.Database.CreateContext())
        {
            await new AgentConfigurationService(new EfAgentConfigurationStore(context)).ReplaceAccessAsync(fixture.Admin.Id, fixture.Agent.AgentId, [], [], "clear-agent", default);
            await new EfDocumentCatalogStore(context).ReplaceAccessAsync(fixture.Admin.Id, fixture.Document.Id, [], [], "clear-document", default);
        }
        await fixture.AssertHeadAsync(false);
    }

    [PostgreSqlFact]
    public async Task HttpCommandsPersistScopesValidateReferencesAndDenyOtherRoles()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var admin = await fixture.HostAsync();
        await LoginAsync(admin, fixture.Admin);
        using var created = await admin.SendAsync(HttpMethod.Post, "/api/admin/departments", """{"name":" New department "}""");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("New department", (await created.Content.ReadFromJsonAsync<DepartmentResponse>())!.Name);
        using var list = await admin.SendAsync(HttpMethod.Get, "/api/admin/departments?limit=1&offset=0");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Single((await list.Content.ReadFromJsonAsync<DepartmentResponse[]>())!);
        var userPath = $"/api/admin/users/{fixture.Head.Id}/departments";
        using var assigned = await admin.SendAsync(HttpMethod.Put, userPath,
            JsonSerializer.Serialize(new { departmentIds = new[] { fixture.First.Id, fixture.First.Id, fixture.Second.Id } }));
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        Assert.Equal(2, (await assigned.Content.ReadFromJsonAsync<UserDepartmentsResponse>())!.DepartmentIds.Count);
        using var readUser = await admin.SendAsync(HttpMethod.Get, userPath);
        Assert.Equal(2, (await readUser.Content.ReadFromJsonAsync<UserDepartmentsResponse>())!.DepartmentIds.Count);
        foreach (var path in fixture.ScopePaths)
        {
            using var scope = await admin.SendAsync(HttpMethod.Put, path,
                JsonSerializer.Serialize(new { isSharedAcrossDepartments = false, departmentIds = new[] { fixture.First.Id } }));
            Assert.Equal(HttpStatusCode.OK, scope.StatusCode);
            using var readScope = await admin.SendAsync(HttpMethod.Get, path);
            Assert.Equal(new[] { fixture.First.Id }, (await readScope.Content.ReadFromJsonAsync<DepartmentScopeResponse>())!.DepartmentIds);
            using var invalid = await admin.SendAsync(HttpMethod.Put, path,
                JsonSerializer.Serialize(new { isSharedAcrossDepartments = true, departmentIds = new[] { fixture.First.Id } }));
            await ErrorAsync(admin, invalid, 400, "validation_failed");
            using var missing = await admin.SendAsync(HttpMethod.Put, path,
                JsonSerializer.Serialize(new { isSharedAcrossDepartments = false, departmentIds = new[] { Guid.NewGuid() } }));
            await ErrorAsync(admin, missing, 409, "conflict");
        }
        await fixture.AssertHeadAsync(true);
        foreach (var user in fixture.Users.Where(user => user.Role != "admin"))
        {
            await using var host = await fixture.HostAsync();
            await LoginAsync(host, user);
            using var denied = await host.SendAsync(HttpMethod.Put, $"/api/admin/users/{user.Id}/departments", """{"departmentIds":[]}""");
            await ErrorAsync(host, denied, 403, "access_denied");
            foreach (var path in fixture.ScopePaths)
            {
                using var scope = await host.SendAsync(HttpMethod.Put, path, """{"isSharedAcrossDepartments":true,"departmentIds":[]}""");
                await ErrorAsync(host, scope, 403, "access_denied");
            }
            using var directory = await host.SendAsync(HttpMethod.Get, "/api/admin/departments");
            await ErrorAsync(host, directory, 403, "access_denied");
        }
        using var csrf = await admin.SendAsync(HttpMethod.Put, userPath, """{"departmentIds":[]}""", csrf: false);
        await ErrorAsync(admin, csrf, 400, "invalid_csrf_token");
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(2, await check.UserDepartments.CountAsync());
        Assert.Equal(fixture.Head.Id, (await check.AgentUserAccess.SingleAsync()).UserId);
        Assert.True(await new EfKnowledgeSourceStore(check).CanManageAsync(fixture.Manager.Id, fixture.Source.Id, default));
        Assert.Single(await check.GroupMemberships.ToArrayAsync()); // Departments did not rewrite ACL groups.
    }

    [PostgreSqlFact]
    public async Task ScopeAndUserAssignmentRollBackWhenAuditCannotBeWritten()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.UserDepartmentsAsync([fixture.First.Id]);
        await fixture.ScopeAllAsync(false, [fixture.First.Id]);
        await using (var context = fixture.Database.CreateContext())
            await context.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_department_audit() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'test department audit failure'; END $$;
                CREATE TRIGGER reject_department_audit BEFORE INSERT ON audit_events
                FOR EACH ROW EXECUTE FUNCTION reject_department_audit();
                """);
        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.UserDepartmentsAsync([fixture.Foreign.Id]));
        foreach (var (resource, id) in fixture.Resources)
            await Assert.ThrowsAsync<DbUpdateException>(() => fixture.ScopeAsync(resource, id, true, []));
        await fixture.AssertHeadAsync(true);
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(fixture.First.Id, (await check.UserDepartments.SingleAsync()).DepartmentId);
        Assert.Empty(await check.DepartmentSharedAgents.ToArrayAsync());
        Assert.Empty(await check.DepartmentSharedDocuments.ToArrayAsync());
        Assert.Empty(await check.DepartmentSharedSources.ToArrayAsync());
        Assert.Equal(2, (await check.Documents.SingleAsync()).AccessVersion);
    }

    [PostgreSqlFact]
    public async Task UpgradePreservesExistingDataAndFailsClosedWithoutInventingDepartments()
    {
        await using var fixture = await Fixture.CreateAsync(previousSchema: true);
        await using var context = fixture.Database.CreateContext();
        var usersBefore = await context.Users.AsNoTracking().OrderBy(user => user.Id).Select(user => new { user.Id, user.PasswordHash, user.Role }).ToArrayAsync();
        await context.Database.MigrateAsync();
        await context.Database.MigrateAsync();
        Assert.Equal(usersBefore, await context.Users.AsNoTracking().OrderBy(user => user.Id).Select(user => new { user.Id, user.PasswordHash, user.Role }).ToArrayAsync());
        Assert.Equal(26, (await context.Database.GetAppliedMigrationsAsync()).Count());
        Assert.Empty(await context.Departments.ToArrayAsync());
        Assert.Empty(await context.UserDepartments.ToArrayAsync());
        Assert.Empty(await context.DepartmentSharedDocuments.ToArrayAsync());
        Assert.Equal(fixture.Head.Id, (await context.AgentUserAccess.SingleAsync()).UserId);
        await fixture.AssertHeadAsync(false);
        // The ordinary reader retains its independent ACL; only the head receives the new boundary.
        Assert.Single(await new EfDocumentCatalogStore(context).ReadableAsync(fixture.Reader.Id, default));
        var first = await fixture.Service(context).CreateAsync(fixture.Admin.Id, "explicit", "create-dept", default);
        var error = await Assert.ThrowsAsync<PostgresException>(() => context.GetService<IMigrator>().MigrateAsync(Previous));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(first.Id, (await context.Departments.SingleAsync()).Id);
        Assert.Equal(10, (await context.Database.GetAppliedMigrationsAsync()).Count());
    }

    private static async Task LoginAsync(Host host, AppUser user)
    {
        using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = user.Username, password = "department-test-password" }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
    private static async Task ErrorAsync(Host host, HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal(code, body["code"]!.GetValue<string>());
        Assert.Equal(host.RequestId, body["requestId"]!.GetValue<string>());
        Assert.Null(body["stackTrace"]); Assert.Null(body["exception"]);
    }
    private sealed class CurrentUser(Guid id) : ICurrentUser { public Guid UserId => id; public Guid SessionId => Guid.Empty; }
    private sealed class CountingReader : IDocumentContentReader
    {
        public int Reads { get; private set; }
        public Task<DocumentContentSnapshot> ReadAsync(string relativePath, CancellationToken token)
        {
            Reads++;
            return Task.FromResult(new DocumentContentSnapshot("DEPARTMENT_TEXT", new string('a', 64), "department.txt", "text/plain", 15,
                DateTime.UtcNow, new string('b', 64), [new("DEPARTMENT_TEXT")]));
        }
    }
    private sealed class Fixture(Database database) : IAsyncDisposable
    {
        public Database Database { get; } = database;
        public AppUser Admin { get; } = User("admin");
        public AppUser Head { get; } = User("department_head");
        public AppUser Manager { get; } = User("knowledge_admin");
        public AppUser Reader { get; } = User("user");
        public AppUser Auditor { get; } = User("auditor");
        public AppUser[] Users => [Admin, Head, Manager, Reader, Auditor];
        public DepartmentResponse First { get; private set; } = null!;
        public DepartmentResponse Second { get; private set; } = null!;
        public DepartmentResponse Foreign { get; private set; } = null!;
        public AgentVersion Agent { get; private set; } = null!;
        public KnowledgeSource Source { get; private set; } = null!;
        public Document Document { get; private set; } = null!;
        public (DepartmentResource Kind, Guid Id)[] Resources => [(DepartmentResource.Agent, Agent.AgentId), (DepartmentResource.KnowledgeSource, Source.Id), (DepartmentResource.Document, Document.Id)];
        public string[] ScopePaths => [$"/api/admin/agents/{Agent.AgentId}/departments", $"/api/admin/knowledge-sources/{Source.Id}/departments", $"/api/admin/documents/{Document.Id}/departments"];
        public DepartmentService Service(ChatDbContext context) => new(new EfDepartmentStore(context), PaginationOptions.Default);
        public static async Task<Fixture> CreateAsync(bool previousSchema = false)
        {
            var fixture = new Fixture(await Database.CreateAsync());
            try
            {
                await using var context = fixture.Database.CreateContext();
                if (previousSchema) await context.GetService<IMigrator>().MigrateAsync(Previous); else await context.Database.MigrateAsync();
                var hasher = new UserPasswordHasher();
                foreach (var user in fixture.Users) user.PasswordHash = hasher.Hash(user, "department-test-password");
                context.Users.AddRange(fixture.Users);
                var group = new AppGroup { Name = "ACL only" };
                context.Groups.Add(group);
                context.GroupMemberships.Add(new GroupMembership { GroupId = group.Id, UserId = fixture.Head.Id });
                await context.SaveChangesAsync();
                fixture.Source = await new KnowledgeSourceService(new EfKnowledgeSourceStore(context)).SaveAsync(fixture.Admin.Id, null, "department source", "", true, [fixture.Manager.Id], [], "seed-source", default);
                fixture.Agent = await new AgentConfigurationService(new EfAgentConfigurationStore(context)).SaveAsync(fixture.Admin.Id, null,
                    PostgresAgentConfigurationTests.Request([fixture.Head.Id], [group.Id], [fixture.Source.Id]), "seed-agent", default);
                fixture.Document = new Document
                {
                    RelativePath = "department.txt",
                    OwnerId = fixture.Admin.Id,
                    ContentHash = new string('a', 64),
                    ExtractionKey = new string('b', 64),
                    Users = [new DocumentUserAccess { UserId = fixture.Head.Id }, new DocumentUserAccess { UserId = fixture.Reader.Id }],
                    Groups = [new DocumentGroupAccess { GroupId = group.Id }],
                    KnowledgeSources = [new DocumentKnowledgeSource { KnowledgeSourceId = fixture.Source.Id }],
                    Fragments = [new DocumentFragment { Id = Guid.NewGuid(), Ordinal = 0, Text = "DEPARTMENT_TEXT", ContentHash = new string('a', 64), ExtractionKey = new string('b', 64) }]
                };
                if (previousSchema) await LegacyDocuments.InsertAsync(context, fixture.Document);
                else { context.Documents.Add(fixture.Document); await context.SaveChangesAsync(); }
                if (!previousSchema)
                {
                    fixture.First = await fixture.Service(context).CreateAsync(fixture.Admin.Id, "A", "seed-department-a", default);
                    fixture.Second = await fixture.Service(context).CreateAsync(fixture.Admin.Id, "B", "seed-department-b", default);
                    fixture.Foreign = await fixture.Service(context).CreateAsync(fixture.Admin.Id, "C", "seed-department-c", default);
                }
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }
        public async Task UserDepartmentsAsync(Guid[] ids)
        { await using var context = Database.CreateContext(); await Service(context).ReplaceUserAsync(Admin.Id, Head.Id, ids, "set-user-departments", default); }
        public async Task ScopeAsync(DepartmentResource resource, Guid id, bool shared, Guid[] ids)
        { await using var context = Database.CreateContext(); await Service(context).ReplaceScopeAsync(Admin.Id, resource, id, shared, ids, "set-resource-departments", default); }
        public async Task ScopeAllAsync(bool shared, Guid[] ids)
        { foreach (var (kind, id) in Resources) await ScopeAsync(kind, id, shared, ids); }
        public async Task GrantHeadAsync()
        {
            await using var context = Database.CreateContext();
            await new AgentConfigurationService(new EfAgentConfigurationStore(context)).ReplaceAccessAsync(Admin.Id, Agent.AgentId, [Head.Id], [], "grant-agent", default);
            await new EfDocumentCatalogStore(context).ReplaceAccessAsync(Admin.Id, Document.Id, [Head.Id, Reader.Id], [], "grant-document", default);
        }
        public async Task AssertHeadAsync(bool expected)
        {
            await using var context = Database.CreateContext();
            Assert.Equal(expected, await new EfAgentConfigurationStore(context).GetAvailableAsync(Head.Id, Agent.AgentId, default) is not null);
            Assert.Equal(expected, await new EfAgentChatStore(context).CreateAsync(Head.Id, Agent.AgentId, "boundary test", default) is not null);
            var catalog = new EfDocumentCatalogStore(context);
            Assert.Equal(expected, (await catalog.ReadableAsync(Head.Id, default)).Any());
            if (expected) Assert.Single(await catalog.ReadFragmentsAsync(Head.Id, Document.Id, default));
            else
            {
                await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => catalog.ReadFragmentsAsync(Head.Id, Document.Id, default));
                var reader = new CountingReader();
                await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new FileDocumentLibrary(catalog, reader, new CurrentUser(Head.Id)).LoadAsync(default));
                Assert.Equal(0, reader.Reads);
            }
        }
        public Task<Host> HostAsync() => Host.StartAsync(failGeneration: false, configureServices: services =>
        {
            services.AddScoped(_ => Database.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
            services.AddScoped<IDocumentLibrary, FileDocumentLibrary>();
            services.AddSingleton<IDocumentContentReader, CountingReader>();
        });
        private static AppUser User(string role) => new() { Username = "dept-" + role, NormalizedUsername = ("dept-" + role).ToUpperInvariant(), Role = role };
        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}
