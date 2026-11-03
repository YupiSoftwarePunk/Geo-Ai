using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDocumentSourcesTests
{
    [PostgreSqlFact]
    public async Task ReplacementReturnsCurrentIdsPreservesAclAndRevokesOldManagementAndJobAccess()
    {
        await using var f = await Fixture.Start(fixtures: true);
        await f.Login("manager");
        using (var before = await f.Host.SendAsync(HttpMethod.Get, "/api/admin/documents/" + f.Document.Id))
        { Assert.Equal(HttpStatusCode.OK, before.StatusCode); Assert.Equal(f.First.Id, Assert.Single((await before.Content.ReadFromJsonAsync<DocumentAdministrationResponse>())!.KnowledgeSourceIds)); }
        using (var job = await f.Host.SendAsync(HttpMethod.Get, "/api/jobs/" + f.Job.Id)) Assert.Equal(HttpStatusCode.OK, job.StatusCode);
        using (var content = await f.Host.SendAsync(HttpMethod.Get, "/api/documents/" + f.Document.Id)) Assert.Equal(HttpStatusCode.NotFound, content.StatusCode);
        await f.Login("admin"); f.Host.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", "AdminDocuments_SetSources.success");
        using var replaced = await f.Put([f.Second.Id, f.Second.Id]); Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.False(replaced.Headers.Contains("X-API-Implementation"));
        var body = (await replaced.Content.ReadFromJsonAsync<DocumentAdministrationResponse>())!;
        Assert.Equal(f.Second.Id, Assert.Single(body.KnowledgeSourceIds)); Assert.Equal(f.Reader.Id, Assert.Single(body.Access.UserIds));
        Assert.Equal(f.Reader.Id, body.Document.OwnerId); Assert.True(body.Document.IsEnabled);
        using var repeated = await f.Put([f.Second.Id]); Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        await using (var check = f.Database.CreateContext())
        {
            var doc = await check.Documents.SingleAsync(); Assert.Equal(2, doc.AccessVersion); Assert.Equal(f.Document.ContentHash, doc.ContentHash);
            Assert.Equal("PRIVATE_FRAGMENT", (await check.DocumentFragments.SingleAsync()).Text);
            Assert.Single(await check.DocumentUserAccess.ToArrayAsync()); Assert.Empty(await check.DocumentGroupAccess.ToArrayAsync());
            var audit = await check.AuditEvents.SingleAsync(entry => entry.Action == "document.sources_replaced");
            using var changes = JsonDocument.Parse(audit.Changes!);
            Assert.Equal(f.First.Id, changes.RootElement.GetProperty("OldSourceIds")[0].GetGuid());
            Assert.Equal(f.Second.Id, changes.RootElement.GetProperty("SourceIds")[0].GetGuid());
            Assert.Equal(f.Admin.Id, audit.ActorUserId); Assert.False(string.IsNullOrWhiteSpace(audit.RequestId)); Assert.DoesNotContain("PRIVATE", audit.Changes!);
            Assert.Equal(ProcessingJobState.Queued, (await check.ProcessingJobs.SingleAsync()).Status);
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfDocumentCatalogStore(check).ValidateAsync(f.Reader.Id, [f.Reference], default));
        }
        await f.Login("manager");
        foreach (var path in new[] { "/api/admin/documents/" + f.Document.Id, "/api/jobs/" + f.Job.Id })
        { using var revoked = await f.Host.SendAsync(HttpMethod.Get, path); Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode); }
        using (var forbidden = await f.Put([])) Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        await f.Login("reader"); using var stillReadable = await f.Host.SendAsync(HttpMethod.Get, "/api/documents/" + f.Document.Id); Assert.Equal(HttpStatusCode.OK, stillReadable.StatusCode);
        await f.Login("admin"); using var cleared = await f.Put([]); Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Empty((await cleared.Content.ReadFromJsonAsync<DocumentAdministrationResponse>())!.KnowledgeSourceIds);
        using var get = await f.Host.SendAsync(HttpMethod.Get, "/api/admin/documents/" + f.Document.Id);
        Assert.Empty((await get.Content.ReadFromJsonAsync<DocumentAdministrationResponse>())!.KnowledgeSourceIds);
        await using var final = f.Database.CreateContext(); Assert.Equal(3, (await final.Documents.SingleAsync()).AccessVersion);
        Assert.Equal(2, await final.AuditEvents.CountAsync(entry => entry.Action == "document.sources_replaced"));
        Assert.Equal(0, f.Host.Generator.Calls);
    }

    [PostgreSqlFact]
    public async Task UnknownSourcesAndAuditFailureRollBackLinksVersionAndAudit()
    {
        await using var f = await Fixture.Start(); await f.Login("admin");
        using (var unknown = await f.Put([f.Second.Id, Guid.NewGuid()]))
        { Assert.Equal(HttpStatusCode.Conflict, unknown.StatusCode); Assert.Contains("conflict", await unknown.Content.ReadAsStringAsync()); }
        await f.AssertOriginal();
        using var missing = await f.Put([], Guid.NewGuid()); Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await using (var db = f.Database.CreateContext()) await db.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events ADD CONSTRAINT deny_document_source_audit CHECK (\"Action\" <> 'document.sources_replaced') NOT VALID");
        using var failure = await f.Put([f.Second.Id]); Assert.Equal(HttpStatusCode.InternalServerError, failure.StatusCode);
        Assert.DoesNotContain("deny_document_source_audit", await failure.Content.ReadAsStringAsync());
        await f.AssertOriginal();
    }

    [PostgreSqlFact]
    public async Task ConcurrentReplacementsDoNotMergeSetsOrLoseVersionUpdates()
    {
        await using var f = await Fixture.Start(); await f.Login("admin");
        using var csrf = await f.Host.SendAsync(HttpMethod.Get, "/api/auth/csrf");
        var responses = await Task.WhenAll(f.Put([]), f.Put([f.Second.Id]));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.Empty((await responses[0].Content.ReadFromJsonAsync<DocumentAdministrationResponse>())!.KnowledgeSourceIds);
            Assert.Equal(f.Second.Id, Assert.Single((await responses[1].Content.ReadFromJsonAsync<DocumentAdministrationResponse>())!.KnowledgeSourceIds));
        }
        finally { foreach (var response in responses) response.Dispose(); }
        await using var db = f.Database.CreateContext();
        Assert.Equal(3, (await db.Documents.SingleAsync()).AccessVersion);
        var links = await db.DocumentKnowledgeSources.Select(link => link.KnowledgeSourceId).ToArrayAsync();
        Assert.True(links.Length == 0 || links.SequenceEqual([f.Second.Id]));
        var audits = await db.AuditEvents.Where(entry => entry.Action == "document.sources_replaced").ToArrayAsync(); Assert.Equal(2, audits.Length);
        var chain = audits.Select(entry => JsonDocument.Parse(entry.Changes!)).ToArray();
        try { Assert.Single(chain, change => change.RootElement.GetProperty("OldSourceIds").EnumerateArray().Any(id => id.GetGuid() == f.First.Id)); }
        finally { foreach (var change in chain) change.Dispose(); }
    }

    private sealed class Fixture(Database database, Host host, AppUser[] users, KnowledgeSource first, KnowledgeSource second, Document document, ProcessingJob job) : IAsyncDisposable
    {
        internal Database Database => database; internal Host Host => host;
        internal AppUser Admin => users[0]; internal AppUser Reader => users[2];
        internal KnowledgeSource First => first; internal KnowledgeSource Second => second;
        internal Document Document => document; internal ProcessingJob Job => job;
        internal SourceDocument Reference => new(document.RelativePath, "", document.Id, document.ContentHash, document.AccessVersion, Reader.Id);
        internal static async Task<Fixture> Start(bool fixtures = false)
        {
            var database = await Database.CreateAsync();
            try
            {
                var users = new[] { ("admin", "admin"), ("manager", "knowledge_admin"), ("reader", "user") }.Select(item =>
                { var user = new AppUser { Username = item.Item1, NormalizedUsername = item.Item1.ToUpperInvariant(), Role = item.Item2 }; user.PasswordHash = new UserPasswordHasher().Hash(user, "source-test-password"); return user; }).ToArray();
                var first = new KnowledgeSource { Name = "first", UpdatedByUserId = users[0].Id };
                var second = new KnowledgeSource { Name = "disabled", IsEnabled = false, UpdatedByUserId = users[0].Id };
                var document = new Document { OwnerId = users[2].Id, RelativePath = "not-read.txt", ContentHash = new string('b', 64), ExtractionKey = new string('c', 64), FileName = "not-read.txt" };
                var job = new ProcessingJob
                {
                    DocumentId = document.Id,
                    KnowledgeSourceId = first.Id,
                    RequestedByUserId = users[1].Id,
                    DocumentAccessVersion = document.AccessVersion,
                    ContentHash = document.ContentHash,
                    ExtractionKey = document.ExtractionKey
                };
                await using (var db = database.CreateContext())
                {
                    await db.Database.MigrateAsync(); db.AddRange(users); db.AddRange(first, second, document, job);
                    db.KnowledgeSourceUserAccess.Add(new() { KnowledgeSourceId = first.Id, UserId = users[1].Id });
                    db.DocumentKnowledgeSources.Add(new() { DocumentId = document.Id, KnowledgeSourceId = first.Id });
                    db.DocumentUserAccess.Add(new() { DocumentId = document.Id, UserId = users[2].Id });
                    db.DocumentFragments.Add(new() { Id = Guid.NewGuid(), DocumentId = document.Id, Ordinal = 0, Text = "PRIVATE_FRAGMENT", ContentHash = document.ContentHash, ExtractionKey = document.ExtractionKey });
                    await db.SaveChangesAsync();
                }
                var host = await Host.StartAsync(configureServices: services =>
                {
                    services.AddSingleton(new ApiFixtureOptions(fixtures)); services.AddScoped(_ => database.CreateContext());
                    services.AddScoped<IAccountStore, EfAccountStore>(); services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
                    services.AddScoped<IProcessingJobStore, EfProcessingJobStore>(); services.AddSingleton<IDocumentContentReader, NoContentReader>();
                });
                return new(database, host, users, first, second, document, job);
            }
            catch { await database.DisposeAsync(); throw; }
        }
        internal async Task Login(string name)
        { using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = name, password = "source-test-password" })); Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
        internal Task<HttpResponseMessage> Put(Guid[] sourceIds, Guid? id = null) => host.SendAsync(HttpMethod.Put, "/api/admin/documents/" + (id ?? document.Id) + "/sources", JsonSerializer.Serialize(new { knowledgeSourceIds = sourceIds }));
        internal async Task AssertOriginal()
        {
            await using var db = database.CreateContext(); Assert.Equal(1, (await db.Documents.SingleAsync()).AccessVersion);
            Assert.Equal(first.Id, (await db.DocumentKnowledgeSources.SingleAsync()).KnowledgeSourceId);
            Assert.Empty(await db.AuditEvents.Where(entry => entry.Action == "document.sources_replaced").ToArrayAsync());
        }
        public async ValueTask DisposeAsync() { await host.DisposeAsync(); await database.DisposeAsync(); }
    }

    private sealed class NoContentReader : IDocumentContentReader
    { public Task<DocumentContentSnapshot> ReadAsync(string path, CancellationToken token) => throw new InvalidOperationException("Source reassignment must not read the file."); }
}
