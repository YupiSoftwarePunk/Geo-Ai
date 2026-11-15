using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDocumentRegistrationTests
{
    [PostgreSqlFact]
    public async Task RegistrationPersistsSnapshotAclSourcesAndAuditWithoutIndexingAndRejectsDuplicate()
    {
        await using var fixture = await Fixture.Start(fixturesEnabled: true);
        var file = await fixture.Pick("first.txt", "PRIVATE_CONTENT_FOR_REGISTRATION");
        foreach (var duplicate in new[] { false, true })
        {
            // Fixture mode never changes registration semantics.
            var body = JsonSerializer.Serialize(new
            {
                sourceFileId = file.SourceFileId,
                knowledgeSourceIds = new[] { fixture.Source.Id, fixture.Source.Id },
                access = new { userIds = new[] { fixture.Reader.Id, fixture.Reader.Id }, groupIds = new[] { fixture.Group.Id, fixture.Group.Id } },
                ownerId = fixture.Reader.Id,
                relativePath = "ignored.txt",
                contentHash = "ignored",
                isEnabled = false
            });
            using var response = await fixture.Host.SendAsync(HttpMethod.Post, "/api/admin/documents", body);
            Assert.Equal(duplicate ? HttpStatusCode.Conflict : HttpStatusCode.Created, response.StatusCode);
            if (duplicate) { Assert.Contains("document_already_registered", await response.Content.ReadAsStringAsync()); continue; }
            var result = (await response.Content.ReadFromJsonAsync<DocumentAdministrationResponse>())!;
            Assert.Equal(fixture.Admin.Id, result.Document.OwnerId);
            Assert.Equal(result.Document.Id.ToString(), result.Document.SourceFileId);
            Assert.NotEqual(file.SourceFileId, result.Document.SourceFileId);
            Assert.Equal("first.txt", result.Document.FileName); Assert.True(result.Document.IsEnabled);
            Assert.Null(result.Document.Status); Assert.Null(result.Document.LastJobId);
            Assert.Equal(fixture.Reader.Id, Assert.Single(result.Access.UserIds)); Assert.Equal(fixture.Group.Id, Assert.Single(result.Access.GroupIds));
            using var get = await fixture.Host.SendAsync(HttpMethod.Get, response.Headers.Location!.PathAndQuery);
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        }
        await using var db = fixture.Database.CreateContext();
        var document = await db.Documents.SingleAsync();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("PRIVATE_CONTENT_FOR_REGISTRATION"))), document.ContentHash);
        Assert.Equal(file.SizeBytes, document.SizeBytes);
        // PostgreSQL timestamps have microsecond precision; file timestamps can have 100 ns precision.
        Assert.InRange(Math.Abs(file.ModifiedAtUtc.UtcDateTime.Ticks - document.ModifiedAtUtc!.Value.Ticks), 0, 10);
        var fragment = await db.DocumentFragments.SingleAsync(); Assert.Equal("PRIVATE_CONTENT_FOR_REGISTRATION", fragment.Text);
        Assert.Equal(document.ContentHash, fragment.ContentHash); Assert.Equal(0, fragment.Ordinal);
        Assert.Single(await db.DocumentUserAccess.ToArrayAsync()); Assert.Single(await db.DocumentGroupAccess.ToArrayAsync());
        Assert.Single(await db.DocumentKnowledgeSources.ToArrayAsync()); Assert.Empty(await db.ProcessingJobs.ToArrayAsync());
        var audit = await db.AuditEvents.Where(entry => entry.EntityType == "document").SingleAsync(); Assert.Equal("document.registered", audit.Action);
        Assert.Equal(fixture.Admin.Id, audit.ActorUserId); Assert.False(string.IsNullOrWhiteSpace(audit.RequestId));
        Assert.DoesNotContain("PRIVATE_CONTENT", audit.Changes!); Assert.DoesNotContain(file.SourceFileId, audit.Changes!);
        Assert.Equal(0, fixture.Host.Generator.Calls);
    }

    [PostgreSqlFact]
    public async Task UnknownReferencesRollBackEverythingAndChangedOrMissingFilesAreRejected()
    {
        await using var fixture = await Fixture.Start();
        var file = await fixture.Pick("first.txt", "PRIVATE_CONTENT");
        foreach (var field in new[] { "user", "group", "source" })
        {
            var body = JsonSerializer.Serialize(new
            {
                sourceFileId = file.SourceFileId,
                knowledgeSourceIds = field == "source" ? new[] { Guid.NewGuid() } : Array.Empty<Guid>(),
                access = new { userIds = field == "user" ? new[] { Guid.NewGuid() } : [], groupIds = field == "group" ? new[] { Guid.NewGuid() } : [] }
            });
            using var response = await fixture.Host.SendAsync(HttpMethod.Post, "/api/admin/documents", body);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode); Assert.Contains("document_reference_conflict", await response.Content.ReadAsStringAsync());
            await fixture.AssertEmpty();
        }
        await File.AppendAllTextAsync(Path.Combine(fixture.Root, "first.txt"), "CHANGED");
        using var changed = await fixture.Post(file.SourceFileId); Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Contains("source_file_changed", await changed.Content.ReadAsStringAsync());
        var missing = await fixture.Pick("missing.txt", "PRIVATE_CONTENT"); File.Delete(Path.Combine(fixture.Root, "missing.txt"));
        using var unavailable = await fixture.Post(missing.SourceFileId); Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        var empty = await fixture.Pick("empty.txt", "   ");
        using var unreadable = await fixture.Post(empty.SourceFileId); Assert.Equal(HttpStatusCode.BadRequest, unreadable.StatusCode);
        await fixture.AssertEmpty();
        using var valid = await fixture.Post((await fixture.Pick("valid.txt", "VALID")).SourceFileId);
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
    }

    [PostgreSqlFact]
    public async Task RoleRevokedDuringExtractionPreventsCommit()
    {
        await using var fixture = await Fixture.Start(revokeDuringRead: true);
        var file = await fixture.Pick("first.txt", "PRIVATE_CONTENT");
        using var response = await fixture.Post(file.SourceFileId); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await fixture.AssertEmpty();
    }

    [PostgreSqlFact]
    public async Task TwoConcurrentRegistrationsCreateOnlyOneDocument()
    {
        await using var fixture = await Fixture.Start();
        var file = await fixture.Pick("first.txt", "PRIVATE_CONTENT");
        using var warmup = await fixture.Host.SendAsync(HttpMethod.Get, "/api/auth/csrf");
        var results = await Task.WhenAll(fixture.Post(file.SourceFileId), fixture.Post(file.SourceFileId));
        try { Assert.Equal(new[] { 201, 409 }, results.Select(result => (int)result.StatusCode).Order().ToArray()); }
        finally { foreach (var result in results) result.Dispose(); }
        await using var db = fixture.Database.CreateContext();
        Assert.Single(await db.Documents.ToArrayAsync()); Assert.Single(await db.AuditEvents.Where(entry => entry.EntityType == "document").ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task ChangedContentRequiresRefreshAndCannotReplaceIdentityOrAssignments()
    {
        await using var fixture = await Fixture.Start();
        var original = await fixture.Pick("versioned.txt", "original content");
        using var created = await fixture.Host.SendAsync(HttpMethod.Post, "/api/admin/documents", JsonSerializer.Serialize(new
        {
            sourceFileId = original.SourceFileId,
            knowledgeSourceIds = new[] { fixture.Source.Id },
            access = new { userIds = new[] { fixture.Reader.Id }, groupIds = new[] { fixture.Group.Id } }
        }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<DocumentAdministrationResponse>())!.Document.Id;
        var updated = await fixture.Pick("versioned.txt", "new content with a different length");
        using var conflict = await fixture.Post(updated.SourceFileId);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Contains("document_version_changed", await conflict.Content.ReadAsStringAsync());
        Assert.DoesNotContain(fixture.Root, await conflict.Content.ReadAsStringAsync());
        await using var db = fixture.Database.CreateContext();
        var before = await db.Documents.SingleAsync();
        Assert.Equal(id, before.Id);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("original content"))), before.ContentHash);
        Assert.Single(await db.AuditEvents.Where(e => e.Action == "document.registered").ToArrayAsync());
        var reader = new DocumentContentReader(fixture.Host.Services.GetRequiredService<BackendOptions>(), settings: TestDocumentLimits.Settings);
        var snapshot = await reader.ReadAsync("versioned.txt", default);
        await new EfDocumentCatalogStore(db).RefreshAsync(fixture.Admin.Id, id, snapshot, "version-refresh", default);
        var refreshed = await db.Documents.AsNoTracking().SingleAsync();
        Assert.Equal(id, refreshed.Id); Assert.Equal(fixture.Admin.Id, refreshed.OwnerId);
        Assert.Equal(snapshot.ContentHash, refreshed.ContentHash);
        Assert.Equal(2, refreshed.AccessVersion);
        Assert.Equal(fixture.Reader.Id, (await db.DocumentUserAccess.SingleAsync()).UserId);
        Assert.Equal(fixture.Group.Id, (await db.DocumentGroupAccess.SingleAsync()).GroupId);
        Assert.Equal(fixture.Source.Id, (await db.DocumentKnowledgeSources.SingleAsync()).KnowledgeSourceId);
        Assert.All(await db.DocumentFragments.ToArrayAsync(), f => Assert.Equal(snapshot.ContentHash, f.ContentHash));
        using var repeated = await fixture.Post(updated.SourceFileId);
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
        Assert.Contains("document_already_registered", await repeated.Content.ReadAsStringAsync());
    }

    private sealed class Fixture(Database database, AppUser admin, AppUser reader, AppGroup group, KnowledgeSource source, Host host) : IAsyncDisposable
    {
        internal Database Database => database;
        internal Host Host => host;
        internal AppUser Admin => admin;
        internal AppUser Reader => reader;
        internal AppGroup Group => group;
        internal KnowledgeSource Source => source;
        internal string Root => host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot;
        internal static async Task<Fixture> Start(bool revokeDuringRead = false, bool fixturesEnabled = false)
        {
            var database = await Database.CreateAsync();
            try
            {
                var admin = User("admin", "admin"); var reader = User("reader", "user");
                var group = new AppGroup { Name = "Readers" }; var source = new KnowledgeSource { Name = "Source", UpdatedByUserId = admin.Id };
                await using (var db = database.CreateContext()) { await db.Database.MigrateAsync(); db.AddRange(admin, reader, group, source); await db.SaveChangesAsync(); }
                var host = await Host.StartAsync(configureServices: services =>
                {
                    services.AddSingleton(new doc_reader.Api.Fixtures.ApiFixtureOptions(fixturesEnabled));
                    services.AddScoped(_ => database.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
                    services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
                    if (revokeDuringRead) services.AddScoped<IDocumentContentReader>(provider => new RevokingReader(new DocumentContentReader(provider.GetRequiredService<BackendOptions>(), settings: TestDocumentLimits.Settings), database, admin.Id));
                });
                using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"admin","password":"registration-test-password"}""");
                Assert.Equal(HttpStatusCode.OK, login.StatusCode);
                return new(database, admin, reader, group, source, host);
            }
            catch { await database.DisposeAsync(); throw; }
        }
        internal async Task<ServerDocumentFileResponse> Pick(string name, string text)
        {
            await File.WriteAllTextAsync(Path.Combine(Root, name), text);
            using var response = await host.SendAsync(HttpMethod.Get, "/api/admin/document-files"); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<ServerDocumentFileResponse[]>())!.Single(file => file.FileName == name);
        }
        internal Task<HttpResponseMessage> Post(string id) => host.SendAsync(HttpMethod.Post, "/api/admin/documents", JsonSerializer.Serialize(new { sourceFileId = id, knowledgeSourceIds = Array.Empty<Guid>(), access = new { userIds = Array.Empty<Guid>(), groupIds = Array.Empty<Guid>() } }));
        internal async Task AssertEmpty()
        {
            await using var db = database.CreateContext(); Assert.Empty(await db.Documents.ToArrayAsync());
            Assert.Empty(await db.DocumentFragments.ToArrayAsync()); Assert.Empty(await db.DocumentKnowledgeSources.ToArrayAsync());
            Assert.Empty(await db.DocumentUserAccess.ToArrayAsync()); Assert.Empty(await db.DocumentGroupAccess.ToArrayAsync());
            Assert.Empty(await db.AuditEvents.Where(entry => entry.EntityType == "document").ToArrayAsync());
        }
        public async ValueTask DisposeAsync() { await host.DisposeAsync(); await database.DisposeAsync(); }
        private static AppUser User(string name, string role)
        { var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role }; user.PasswordHash = new UserPasswordHasher().Hash(user, "registration-test-password"); return user; }
    }

    private sealed class RevokingReader(IDocumentContentReader reader, Database database, Guid adminId) : IDocumentContentReader
    {
        public async Task<DocumentContentSnapshot> ReadAsync(string path, CancellationToken token)
        {
            var content = await reader.ReadAsync(path, token);
            await using var db = database.CreateContext();
            await db.Users.Where(user => user.Id == adminId).ExecuteUpdateAsync(update => update.SetProperty(user => user.Role, "user"), token);
            return content;
        }
    }
}
