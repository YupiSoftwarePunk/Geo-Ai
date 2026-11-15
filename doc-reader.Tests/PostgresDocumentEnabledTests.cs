using System.Net;
using System.Net.Http.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDocumentEnabledTests
{
    [PostgreSqlFact]
    public async Task StateChangeRevokesReadsPreservesContentAndRepeatedPutIsANoOp()
    {
        await using var f = await Fixture.Start(); await f.Login("admin");
        var version = f.Document.AccessVersion;
        using (var lockedFile = new FileStream(f.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            using var response = await f.Put(false); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<DocumentAdministrationResponse>())!;
            Assert.False(result.Document.IsEnabled); Assert.Equal(f.Reader.Id, result.Document.OwnerId);
            Assert.Equal(f.Reader.Id, Assert.Single(result.Access.UserIds));
            using var repeat = await f.Put(false); Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        }
        await using (var db = f.Database.CreateContext())
        {
            var saved = await db.Documents.SingleAsync(item => item.Id == f.Document.Id);
            Assert.Equal(version + 1, saved.AccessVersion); Assert.Equal(f.Document.ContentHash, saved.ContentHash);
            Assert.Equal(2, await db.DocumentKnowledgeSources.CountAsync(link => link.DocumentId == saved.Id));
            Assert.Single(await db.DocumentFragments.Where(fragment => fragment.DocumentId == saved.Id).ToArrayAsync());
            Assert.Single(await db.AuditEvents.Where(entry => entry.Action == "document.disabled").ToArrayAsync());
            Assert.Empty(await db.ProcessingJobs.ToArrayAsync());
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfDocumentCatalogStore(db).ValidateAsync(f.Reader.Id, [f.Reference], default));
        }
        await f.Login("user");
        foreach (var suffix in new[] { "", "/download" })
        { using var hidden = await f.Host.SendAsync(HttpMethod.Get, "/api/documents/" + f.Document.Id + suffix); Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode); }
        await f.Login("admin"); using var enable = await f.Put(true); Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        await f.Login("user");
        using var read = await f.Host.SendAsync(HttpMethod.Get, "/api/documents/" + f.Document.Id + "/download");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode); Assert.Equal("PRIVATE_DOCUMENT", await read.Content.ReadAsStringAsync());
        await using var check = f.Database.CreateContext();
        Assert.Equal(version + 2, (await check.Documents.SingleAsync(item => item.Id == f.Document.Id)).AccessVersion);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfDocumentCatalogStore(check).ValidateAsync(f.Reader.Id, [f.Reference], default));
        Assert.Equal(0, f.Host.Generator.Calls);
    }

    [PostgreSqlFact]
    public async Task KnowledgeManagerNeedsEverySourceAndLosesAccessAfterLastGroupRevocation()
    {
        await using var f = await Fixture.Start(fixtures: true); await f.Login("knowledge_admin");
        f.Host.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", "AdminDocuments_SetEnabled.success");
        using var success = await f.Put(false); Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        Assert.False(success.Headers.Contains("X-API-Implementation"));
        foreach (var id in new[] { f.NoSources.Id, f.Unassigned.Id, Guid.NewGuid() })
        { using var denied = await f.Put(false, id); Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode); }
        using var content = await f.Host.SendAsync(HttpMethod.Get, "/api/documents/" + f.Document.Id + "/download");
        Assert.Equal(HttpStatusCode.NotFound, content.StatusCode);
        await using (var db = f.Database.CreateContext()) await db.GroupMemberships.Where(member => member.GroupId == f.FirstGroup.Id).ExecuteDeleteAsync();
        using var secondGroup = await f.Put(true); Assert.Equal(HttpStatusCode.OK, secondGroup.StatusCode);
        await using (var db = f.Database.CreateContext()) await db.GroupMemberships.Where(member => member.GroupId == f.SecondGroup.Id).ExecuteDeleteAsync();
        using var revoked = await f.Put(false); Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        await using (var db = f.Database.CreateContext()) Assert.True((await db.Documents.SingleAsync(item => item.Id == f.Document.Id)).IsEnabled);
        foreach (var role in new[] { "user", "department_head", "auditor" })
        { await f.Login(role); using var denied = await f.Put(false); Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode); }
        await f.Login("admin"); using var noSources = await f.Put(false, f.NoSources.Id); Assert.Equal(HttpStatusCode.OK, noSources.StatusCode);
        using var unknown = await f.Put(false, Guid.NewGuid()); Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [PostgreSqlFact]
    public async Task AuditFailureRollsBackStateAndAccessVersion()
    {
        await using var f = await Fixture.Start(); await f.Login("admin");
        await using (var db = f.Database.CreateContext()) await db.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events ADD CONSTRAINT deny_document_state_audit CHECK (\"Action\" <> 'document.disabled') NOT VALID");
        using var failed = await f.Put(false); Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("deny_document_state_audit", await failed.Content.ReadAsStringAsync());
        await using var check = f.Database.CreateContext(); var saved = await check.Documents.SingleAsync(item => item.Id == f.Document.Id);
        Assert.True(saved.IsEnabled); Assert.Equal(f.Document.AccessVersion, saved.AccessVersion);
        Assert.Empty(await check.AuditEvents.Where(entry => entry.Action == "document.disabled").ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task ConcurrentSourceRevocationIsObservedAfterWaitingForItsLock()
    {
        await using var f = await Fixture.Start(); await f.Login("knowledge_admin");
        await using var writer = f.Database.CreateContext(); await writer.Database.OpenConnectionAsync();
        var pid = ((NpgsqlConnection)writer.Database.GetDbConnection()).ProcessID;
        await using var transaction = await writer.Database.BeginTransactionAsync();
        await writer.KnowledgeSources.FromSqlInterpolated($"SELECT * FROM knowledge_sources WHERE \"Id\" = {f.FirstSource.Id} FOR UPDATE").ToArrayAsync();
        var pending = f.Put(false);
        await WaitForBlock(f.Database, pid);
        await writer.KnowledgeSourceUserAccess.Where(access => access.KnowledgeSourceId == f.FirstSource.Id).ExecuteDeleteAsync();
        await transaction.CommitAsync();
        using var response = await pending; Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await using var check = f.Database.CreateContext(); Assert.True((await check.Documents.SingleAsync(item => item.Id == f.Document.Id)).IsEnabled);
        Assert.Empty(await check.AuditEvents.Where(entry => entry.Action == "document.disabled").ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task ConcurrentNewSourceCannotEscapeTheLockedAssignmentSnapshot()
    {
        await using var f = await Fixture.Start(); await f.Login("knowledge_admin");
        await using var writer = f.Database.CreateContext(); await writer.Database.OpenConnectionAsync();
        var pid = ((NpgsqlConnection)writer.Database.GetDbConnection()).ProcessID;
        await using var transaction = await writer.Database.BeginTransactionAsync();
        await writer.Documents.FromSqlInterpolated($"SELECT * FROM documents WHERE \"Id\" = {f.Document.Id} FOR UPDATE").ToArrayAsync();
        var pending = f.Put(false); await WaitForBlock(f.Database, pid);
        writer.DocumentKnowledgeSources.Add(new() { DocumentId = f.Document.Id, KnowledgeSourceId = f.ThirdSource.Id });
        await writer.SaveChangesAsync(); await transaction.CommitAsync();
        using var response = await pending; Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await using var check = f.Database.CreateContext(); Assert.True((await check.Documents.SingleAsync(item => item.Id == f.Document.Id)).IsEnabled);
    }

    private static async Task WaitForBlock(Database database, int blocker)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE @blocker = ANY(pg_blocking_pids(pid)))", connection);
        command.Parameters.AddWithValue("blocker", blocker);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!(bool)(await command.ExecuteScalarAsync(deadline.Token))!) await Task.Delay(25, deadline.Token);
    }

    private sealed class Fixture(Database database, Host host, AppUser[] users, AppGroup[] groups, KnowledgeSource[] sources) : IAsyncDisposable
    {
        internal Database Database => database;
        internal Host Host => host;
        internal AppUser Reader => users.Single(user => user.Role == "user");
        internal AppGroup FirstGroup => groups[0]; internal AppGroup SecondGroup => groups[1];
        internal KnowledgeSource FirstSource => sources[0]; internal KnowledgeSource ThirdSource => sources[2];
        internal Document Document = null!, NoSources = null!, Unassigned = null!;
        internal string FilePath => Path.Combine(host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot, "shared.txt");
        internal SourceDocument Reference => new(Document.RelativePath, "", Document.Id, Document.ContentHash, Document.AccessVersion, Reader.Id);
        internal static async Task<Fixture> Start(bool fixtures = false)
        {
            var database = await Database.CreateAsync();
            try
            {
                var users = new[] { "admin", "knowledge_admin", "user", "department_head", "auditor" }.Select(role =>
                { var user = new AppUser { Username = role, NormalizedUsername = role.ToUpperInvariant(), Role = role }; user.PasswordHash = new UserPasswordHasher().Hash(user, "state-test-password"); return user; }).ToArray();
                var groups = new[] { new AppGroup { Name = "first" }, new AppGroup { Name = "second" } };
                var sources = Enumerable.Range(0, 3).Select(index => new KnowledgeSource { Name = "source-" + index, UpdatedByUserId = users[0].Id }).ToArray();
                await using (var db = database.CreateContext())
                {
                    await db.Database.MigrateAsync(); db.AddRange(users); db.AddRange(groups); db.AddRange(sources);
                    db.KnowledgeSourceUserAccess.Add(new() { KnowledgeSourceId = sources[0].Id, UserId = users[1].Id });
                    db.KnowledgeSourceGroupAccess.AddRange(groups.Select(group => new KnowledgeSourceGroupAccess { KnowledgeSourceId = sources[1].Id, GroupId = group.Id }));
                    db.GroupMemberships.AddRange(groups.Select(group => new GroupMembership { GroupId = group.Id, UserId = users[1].Id }));
                    await db.SaveChangesAsync();
                }
                var host = await Host.StartAsync(configureServices: services =>
                { services.AddSingleton(new ApiFixtureOptions(fixtures)); services.AddScoped(_ => database.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>(); services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>(); });
                var fixture = new Fixture(database, host, users, groups, sources);
                await File.WriteAllTextAsync(fixture.FilePath, "PRIVATE_DOCUMENT");
                await using (var db = database.CreateContext())
                {
                    var service = new DocumentCatalogService(new EfDocumentCatalogStore(db), new DocumentContentReader(host.Services.GetRequiredService<BackendOptions>(), settings: TestDocumentLimits.Settings));
                    fixture.Document = await service.RegisterAsync(users[0].Id, fixture.Reader.Id, "shared.txt", [fixture.Reader.Id], [], "state-register", default, [sources[0].Id, sources[1].Id]);
                    await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(fixture.FilePath)!, "no-source.txt"), "NO_SOURCE");
                    fixture.NoSources = await service.RegisterAsync(users[0].Id, users[0].Id, "no-source.txt", [], [], "state-no-source", default);
                    await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(fixture.FilePath)!, "unassigned.txt"), "UNASSIGNED");
                    fixture.Unassigned = await service.RegisterAsync(users[0].Id, users[0].Id, "unassigned.txt", [], [], "state-unassigned", default, [sources[2].Id]);
                }
                return fixture;
            }
            catch { await database.DisposeAsync(); throw; }
        }
        internal async Task Login(string role)
        { using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", System.Text.Json.JsonSerializer.Serialize(new { username = role, password = "state-test-password" })); Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
        internal Task<HttpResponseMessage> Put(bool enabled, Guid? id = null) => host.SendAsync(HttpMethod.Put, "/api/admin/documents/" + (id ?? Document.Id) + "/enabled", enabled ? "{\"isEnabled\":true}" : "{\"isEnabled\":false}");
        public async ValueTask DisposeAsync() { await host.DisposeAsync(); await database.DisposeAsync(); }
    }
}
