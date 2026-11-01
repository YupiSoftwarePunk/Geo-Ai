using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.DTO.Processing;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDocumentCatalogHttpTests
{
    [PostgreSqlFact] public Task UserCatalog() => VerifyAsync("user");
    [PostgreSqlFact] public Task HeadCatalog() => VerifyAsync("department_head");
    [PostgreSqlFact] public Task KnowledgeAdminCatalog() => VerifyAsync("knowledge_admin");
    [PostgreSqlFact] public Task AdminCatalogHasNoImplicitReadAccess() => VerifyAsync("admin");
    [PostgreSqlFact] public Task AuditorCannotReadDocumentsEvenWhenAssigned() => VerifyAsync("auditor");

    private static async Task VerifyAsync(string role)
    {
        await using var isolated = await Database.CreateAsync();
        var actor = User("reader", role);
        var other = User("owner", "user");
        var first = Doc(2, other.Id);
        first.FileName = "PRIVATE_NAS\\report.txt";
        first.MediaType = "text/plain";
        first.SizeBytes = 12;
        first.ModifiedAtUtc = DateTime.UtcNow;
        var groupDoc = Doc(4, other.Id);
        var owned = Doc(6, actor.Id);
        var hidden = Doc(1, other.Id);
        var cross = Doc(3, role == "department_head" ? actor.Id : other.Id);
        var disabled = Doc(5, actor.Id); disabled.IsEnabled = false;
        var group1 = new AppGroup { Name = "first" };
        var group2 = new AppGroup { Name = "second" };
        var department = new Department { Name = "assigned" };
        var source = new KnowledgeSource { Name = "source", UpdatedByUserId = other.Id };
        var now = DateTime.UtcNow.AddMinutes(-2);
        var oldJob = new ProcessingJob
        {
            DocumentId = first.Id,
            DocumentAccessVersion = first.AccessVersion,
            KnowledgeSourceId = source.Id,
            ContentHash = first.ContentHash,
            ExtractionKey = new string('a', 64),
            CreatedAtUtc = now,
            FinishedAtUtc = now,
            Status = ProcessingJobState.Failed,
            Failure = ProcessingFailure.ExtractionFailed
        };
        var latest = new ProcessingJob
        {
            Attempt = 2,
            PreviousJobId = oldJob.Id,
            DocumentId = first.Id,
            DocumentAccessVersion = first.AccessVersion,
            KnowledgeSourceId = source.Id,
            ContentHash = first.ContentHash,
            ExtractionKey = new string('a', 64),
            CreatedAtUtc = now.AddSeconds(1)
        };
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync();
            database.Users.AddRange(actor, other);
            database.Groups.AddRange(group1, group2);
            database.Departments.Add(department);
            database.UserDepartments.Add(new() { UserId = actor.Id, DepartmentId = department.Id });
            database.KnowledgeSources.Add(source);
            database.Documents.AddRange(hidden, first, cross, groupDoc, disabled, owned);
            database.DocumentUserAccess.Add(new() { DocumentId = first.Id, UserId = actor.Id });
            database.DocumentGroupAccess.AddRange(new() { DocumentId = groupDoc.Id, GroupId = group1.Id }, new() { DocumentId = groupDoc.Id, GroupId = group2.Id });
            database.GroupMemberships.AddRange(new() { UserId = actor.Id, GroupId = group1.Id }, new() { UserId = actor.Id, GroupId = group2.Id });
            database.DepartmentSharedDocuments.AddRange(new() { DocumentId = first.Id }, new() { DocumentId = groupDoc.Id }, new() { DocumentId = owned.Id });
            database.ProcessingJobs.AddRange(oldJob, latest);
            await database.SaveChangesAsync();
            var readable = await new EfDocumentCatalogStore(database).ListReadableAsync(actor.Id, 0, 4, default);
            Assert.Equal(role == "auditor" ? 0 : 3, readable.Count);
        }
        await using var host = await TestHost.StartAsync(configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
        });
        using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"reader","password":"CATALOG_TEST_PASSWORD"}""");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        if (role == "auditor")
        {
            using var list = await host.SendAsync(HttpMethod.Get, "/api/documents");
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
            using var get = await host.SendAsync(HttpMethod.Get, $"/api/documents/{first.Id}");
            Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
            return;
        }
        var schema = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        foreach (var (document, offset) in new[] { (first, 0), (groupDoc, 1), (owned, 2) })
        {
            using var page = await host.SendAsync(HttpMethod.Get, $"/api/documents?limit=1&offset={offset}");
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var row = Assert.Single((await page.Content.ReadFromJsonAsync<DocumentResponse[]>())!);
            Assert.Equal(document.Id, row.Id);
            Assert.Equal(offset < 2 ? "true" : "false", page.Headers.GetValues("X-Has-More").Single());
            if (offset < 2) Assert.Equal((offset + 1).ToString(), page.Headers.GetValues("X-Next-Offset").Single());
            var body = await page.Content.ReadAsStringAsync();
            Assert.DoesNotContain("PRIVATE_NAS", body);
            Assert.DoesNotContain("relativePath", body);
            Assert.DoesNotContain("claimToken", body);
            HttpContractSchema.AssertValid(HttpContractSchema.BuildSchema(schema,
                schema["paths"]!["/api/documents"]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!), JsonNode.Parse(body));
        }
        var detail = await GetAsync(host, first.Id);
        Assert.Equal(first.Id.ToString(), detail.SourceFileId);
        Assert.Equal(ProcessingStatus.Queued, detail.Status);
        Assert.Equal(latest.Id, detail.LastJobId);
        Assert.Null(detail.Failure);
        Assert.Equal("report.txt", detail.FileName);
        Assert.Equal(12, detail.SizeBytes);
        Assert.NotNull(detail.ModifiedAtUtc);
        await using (var database = isolated.CreateContext())
        {
            var processing = await database.ProcessingJobs.SingleAsync(job => job.Id == latest.Id);
            processing.Start(Guid.NewGuid(), DateTime.UtcNow);
            await database.SaveChangesAsync();
            processing.Finish(null, [nameof(ProcessingWarning.MissingLocationMetadata)], 0, DateTime.UtcNow);
            await database.SaveChangesAsync();
        }
        var completed = await GetAsync(host, first.Id);
        Assert.Equal(ProcessingStatus.SucceededWithWarnings, completed.Status);
        Assert.Equal("missing_location_metadata", Assert.Single(completed.Warnings).Code);
        var legacy = await GetAsync(host, owned.Id);
        Assert.Null(legacy.SizeBytes); Assert.Null(legacy.ModifiedAtUtc); Assert.Null(legacy.MediaType); Assert.Null(legacy.FileName);
        Assert.Null(legacy.Status); Assert.Null(legacy.LastJobId);
        foreach (var id in new[] { hidden.Id, cross.Id, disabled.Id, Guid.NewGuid() }) await HiddenAsync(host, id);

        // Membership removal takes effect on the next request, but the second group still grants access.
        await using (var database = isolated.CreateContext())
            await database.GroupMemberships.Where(member => member.GroupId == group1.Id).ExecuteDeleteAsync();
        await GetAsync(host, groupDoc.Id);
        await using (var database = isolated.CreateContext())
            await database.GroupMemberships.Where(member => member.GroupId == group2.Id).ExecuteDeleteAsync();
        await HiddenAsync(host, groupDoc.Id);
        await using (var database = isolated.CreateContext())
            await database.DocumentUserAccess.Where(access => access.DocumentId == first.Id).ExecuteDeleteAsync();
        await HiddenAsync(host, first.Id);
        await GetAsync(host, owned.Id);
        await using (var database = isolated.CreateContext())
            await database.Documents.Where(document => document.Id == owned.Id).ExecuteUpdateAsync(update => update.SetProperty(document => document.IsEnabled, false));
        await HiddenAsync(host, owned.Id);
        using var empty = await host.SendAsync(HttpMethod.Get, "/api/documents");
        Assert.Empty((await empty.Content.ReadFromJsonAsync<DocumentResponse[]>())!);
    }

    private static async Task<DocumentResponse> GetAsync(TestHost host, Guid id)
    {
        using var response = await host.SendAsync(HttpMethod.Get, $"/api/documents/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DocumentResponse>())!;
    }
    private static async Task HiddenAsync(TestHost host, Guid id)
    {
        using var response = await host.SendAsync(HttpMethod.Get, $"/api/documents/{id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<ApiErrorResponse>())!;
        Assert.Equal("not_found", error.Code); Assert.Equal(host.RequestId, error.RequestId);
        Assert.False(response.Headers.Contains("X-Next-Offset"));
    }
    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "CATALOG_TEST_PASSWORD");
        return user;
    }
    private static Document Doc(int number, Guid owner) => new()
    {
        Id = Guid.Parse($"40000000-0000-0000-0000-{number:000000000000}"),
        OwnerId = owner,
        RelativePath = $"PRIVATE_NAS/{number}.txt",
        ContentHash = new string('a', 64)
    };
}
