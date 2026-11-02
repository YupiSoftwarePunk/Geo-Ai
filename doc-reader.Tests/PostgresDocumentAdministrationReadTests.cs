using System.Net;
using System.Net.Http.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Documents;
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
public sealed class PostgresDocumentAdministrationReadTests
{
    [PostgreSqlFact] public Task UserCannotAdministerByDocumentAcl() => VerifyAsync("user");
    [PostgreSqlFact] public Task HeadCannotAdministerByDocumentAcl() => VerifyAsync("department_head");
    [PostgreSqlFact] public Task KnowledgeAdminRequiresAllAssignedSources() => VerifyAsync("knowledge_admin");
    [PostgreSqlFact] public Task SystemAdminReadsMetadataWithoutContentAccess() => VerifyAsync("admin");
    [PostgreSqlFact] public Task AuditorCannotAdminister() => VerifyAsync("auditor");

    private static async Task VerifyAsync(string role)
    {
        await using var isolated = await Database.CreateAsync();
        var actor = User("actor", role); var publisher = User("publisher", "admin"); var reader = User("reader", "user");
        var firstGroup = new AppGroup { Name = "source A" }; var secondGroup = new AppGroup { Name = "source B" }; var readers = new AppGroup { Name = "readers" };
        var docs = Enumerable.Range(1, 5).Select(index => new Document
        {
            Id = Guid.Parse($"10000000-0000-0000-0000-{index:D12}"),
            OwnerId = index == 4 ? actor.Id : publisher.Id,
            RelativePath = $"PRIVATE_PATH/secret-{index}.txt",
            FileName = $"PRIVATE_PATH/document-{index}.txt",
            ContentHash = new string('a', 64),
            IsEnabled = index != 5,
            ExtractionKey = new string('c', 64),
            SizeBytes = 12,
            MediaType = "text/plain"
        }).ToArray();
        Guid sourceA, sourceB, sourceC;
        var stamp = DateTime.UtcNow.AddMinutes(-1);
        ProcessingJob Job(Guid source, int attempt) => new()
        {
            DocumentId = docs[0].Id,
            KnowledgeSourceId = source,
            Attempt = attempt,
            Status = ProcessingJobState.Failed,
            ContentHash = docs[0].ContentHash,
            ExtractionKey = new string('c', 64),
            DocumentAccessVersion = 1,
            CreatedAtUtc = stamp.AddSeconds(attempt),
            FinishedAtUtc = stamp.AddSeconds(attempt + 1),
            Failure = ProcessingFailure.IndexUnavailable
        };
        ProcessingJob linked, oldSource;
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync(); db.Users.AddRange(actor, publisher, reader); db.Groups.AddRange(firstGroup, secondGroup, readers);
            db.GroupMemberships.AddRange(new() { UserId = actor.Id, GroupId = firstGroup.Id }, new() { UserId = actor.Id, GroupId = secondGroup.Id });
            db.Documents.AddRange(docs);
            db.DocumentUserAccess.Add(new() { DocumentId = docs[0].Id, UserId = reader.Id });
            db.DocumentGroupAccess.Add(new() { DocumentId = docs[0].Id, GroupId = readers.Id });
            // A content ACL does not turn an ordinary user/head into a knowledge manager.
            if (role is "user" or "department_head") db.DocumentUserAccess.Add(new() { DocumentId = docs[0].Id, UserId = actor.Id });
            await db.SaveChangesAsync();
            var sources = new doc_reader.Application.Services.KnowledgeSourceService(new EfKnowledgeSourceStore(db));
            sourceA = (await sources.SaveAsync(publisher.Id, null, "A", "", true, [actor.Id], [firstGroup.Id], "seed-A", default)).Id;
            sourceB = (await sources.SaveAsync(publisher.Id, null, "B", "", false, [], [secondGroup.Id], "seed-B", default)).Id;
            sourceC = (await sources.SaveAsync(publisher.Id, null, "C", "", true, [], [], "seed-C", default)).Id;
            db.DocumentKnowledgeSources.AddRange(new() { DocumentId = docs[0].Id, KnowledgeSourceId = sourceA },
                new() { DocumentId = docs[1].Id, KnowledgeSourceId = sourceA }, new() { DocumentId = docs[1].Id, KnowledgeSourceId = sourceB },
                new() { DocumentId = docs[2].Id, KnowledgeSourceId = sourceC }, new() { DocumentId = docs[4].Id, KnowledgeSourceId = sourceA });
            db.DocumentFragments.Add(new() { Id = Guid.NewGuid(), DocumentId = docs[0].Id, Ordinal = 0, Text = "PRIVATE_BODY", ContentHash = new string('b', 64), ExtractionKey = new string('c', 64) });
            linked = Job(sourceA, 1); oldSource = Job(sourceC, 2); oldSource.PreviousJobId = linked.Id;
            db.ProcessingJobs.AddRange(linked, oldSource); await db.SaveChangesAsync();
        }
        var readerProbe = new NoContentReader();
        foreach (var fixtures in new[] { false, true })
        {
            await using var host = await Host.StartAsync(configureServices: services =>
            {
                services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
                services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>(); services.AddSingleton<IDocumentContentReader>(readerProbe);
                services.AddSingleton(new ApiFixtureOptions(fixtures));
            });
            using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"actor","password":"ADMIN_READ_TEST_PASSWORD"}""");
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            host.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", "AdminDocuments_Get.success");
            if (role is not ("admin" or "knowledge_admin"))
            {
                using var deniedList = await host.SendAsync(HttpMethod.Get, "/api/admin/documents"); Assert.Equal(HttpStatusCode.Forbidden, deniedList.StatusCode);
                using var deniedGet = await host.SendAsync(HttpMethod.Get, $"/api/admin/documents/{docs[0].Id}"); Assert.Equal(HttpStatusCode.Forbidden, deniedGet.StatusCode);
                continue;
            }
            var expected = role == "admin" ? docs : [docs[0], docs[1], docs[4]];
            for (var offset = 0; offset < expected.Length; offset++)
            {
                using var page = await host.SendAsync(HttpMethod.Get, $"/api/admin/documents?limit=1&offset={offset}");
                Assert.Equal(HttpStatusCode.OK, page.StatusCode); Assert.False(page.Headers.Contains("X-API-Implementation"));
                Assert.Equal(expected[offset].Id, Assert.Single((await page.Content.ReadFromJsonAsync<DocumentAdministrationResponse[]>())!).Document.Id);
                Assert.Equal(offset < expected.Length - 1 ? "true" : "false", page.Headers.GetValues("X-Has-More").Single());
                await Safe(page);
            }
            using var detail = await host.SendAsync(HttpMethod.Get, $"/api/admin/documents/{docs[0].Id}");
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode); await Safe(detail);
            var dto = (await detail.Content.ReadFromJsonAsync<DocumentAdministrationResponse>())!;
            Assert.Equal("document-1.txt", dto.Document.FileName); Assert.Equal(docs[0].Id.ToString(), dto.Document.SourceFileId);
            Assert.Equal(role == "admin" ? oldSource.Id : linked.Id, dto.Document.LastJobId);
            Assert.Equal(reader.Id, Assert.Single(dto.Access.UserIds)); Assert.Equal(readers.Id, Assert.Single(dto.Access.GroupIds));
            using var content = await host.SendAsync(HttpMethod.Get, $"/api/documents/{docs[0].Id}/download"); Assert.Equal(HttpStatusCode.NotFound, content.StatusCode);
            using var absent = await host.SendAsync(HttpMethod.Get, $"/api/admin/documents/{Guid.NewGuid()}"); Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
            if (role == "knowledge_admin")
            {
                foreach (var index in new[] { 2, 3 })
                { using var hidden = await host.SendAsync(HttpMethod.Get, $"/api/admin/documents/{docs[index].Id}"); Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode); }
                // A second direct/group basis keeps access until the final basis is removed.
                await using (var db = isolated.CreateContext()) await db.KnowledgeSourceUserAccess.Where(access => access.UserId == actor.Id).ExecuteDeleteAsync();
                using var stillAssigned = await host.SendAsync(HttpMethod.Get, $"/api/admin/documents/{docs[0].Id}"); Assert.Equal(HttpStatusCode.OK, stillAssigned.StatusCode);
                await using (var db = isolated.CreateContext()) await db.GroupMemberships.Where(member => member.UserId == actor.Id && member.GroupId == secondGroup.Id).ExecuteDeleteAsync();
                using var partial = await host.SendAsync(HttpMethod.Get, $"/api/admin/documents/{docs[1].Id}"); Assert.Equal(HttpStatusCode.NotFound, partial.StatusCode);
                await using (var db = isolated.CreateContext()) await db.GroupMemberships.Where(member => member.UserId == actor.Id).ExecuteDeleteAsync();
                using var revoked = await host.SendAsync(HttpMethod.Get, $"/api/admin/documents/{docs[0].Id}"); Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
                await using (var db = isolated.CreateContext())
                { db.GroupMemberships.AddRange(new() { UserId = actor.Id, GroupId = firstGroup.Id }, new() { UserId = actor.Id, GroupId = secondGroup.Id }); await db.SaveChangesAsync(); }
            }
            Assert.Equal(0, readerProbe.Calls); Assert.Equal(0, host.Generator.Calls);
        }
        await using var check = isolated.CreateContext(); Assert.Equal(5, await check.Documents.CountAsync()); Assert.Single(await check.DocumentFragments.ToArrayAsync());
    }

    private static async Task Safe(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        foreach (var forbidden in new[] { "PRIVATE_PATH", "PRIVATE_BODY", "ClaimToken", "ExtractionKey", "relative-secret" }) Assert.DoesNotContain(forbidden, text);
    }
    private static AppUser User(string name, string role)
    { var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role }; user.PasswordHash = new UserPasswordHasher().Hash(user, "ADMIN_READ_TEST_PASSWORD"); return user; }
    internal sealed class NoContentReader : IDocumentContentReader
    {
        internal int Calls;
        public Task<DocumentContentSnapshot> ReadAsync(string relativePath, CancellationToken token)
        { Calls++; throw new InvalidOperationException("Administrative GET must not read file contents."); }
    }
}
