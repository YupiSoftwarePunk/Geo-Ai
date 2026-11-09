using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Jobs;
using doc_reader.Application.Services;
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
public sealed class PostgresProcessingJobHttpTests
{
    private const string Password = "PROCESSING_HTTP_TEST_PASSWORD";
    [PostgreSqlFact] public Task RealJobsWithFixturesDisabled() => VerifyAsync(false);
    [PostgreSqlFact] public Task RealJobsWithFixturesEnabled() => VerifyAsync(true);

    private static async Task VerifyAsync(bool fixtures)
    {
        await using var isolated = await Database.CreateAsync();
        var users = new[] { "admin", "knowledge_admin", "user", "department_head", "auditor" }.Select(role =>
        {
            var user = new AppUser { Username = role, NormalizedUsername = role.ToUpperInvariant(), Role = role };
            user.PasswordHash = new UserPasswordHasher().Hash(user, Password); return user;
        }).ToArray();
        var first = new AppGroup { Name = "first" }; var second = new AppGroup { Name = "second" };
        KnowledgeSource Source(string name, bool assigned) => new()
        {
            Name = name,
            UpdatedByUserId = users[0].Id,
            Users = assigned ? [new() { UserId = users[0].Id }] : [],
            Groups = assigned ? [new() { GroupId = first.Id }, new() { GroupId = second.Id }] : []
        };
        var source = Source("source", true); var extra = Source("extra", true); var hidden = Source("hidden", false);
        Document Document(int number, params Guid[] sources) => new()
        {
            OwnerId = users[2].Id,
            RelativePath = $"PRIVATE_PATH/{number}.txt",
            ContentHash = new string('a', 64),
            ExtractionKey = number == 2 ? null : new string('b', 64),
            KnowledgeSources = sources.Select(id => new DocumentKnowledgeSource { KnowledgeSourceId = id }).ToList(),
            Fragments = number == 2 ? [] : [new() { Id = Guid.NewGuid(), Ordinal = 0, Text = "PRIVATE_FRAGMENT", ContentHash = new string('a', 64), ExtractionKey = new string('b', 64) }]
        };
        var documents = Enumerable.Range(0, 6).Select(number => Document(number, source.Id)).ToArray();
        documents[0].KnowledgeSources.Add(new() { KnowledgeSourceId = hidden.Id });
        documents[3].KnowledgeSources.Add(new() { KnowledgeSourceId = extra.Id });
        var hiddenDocument = Document(10, hidden.Id);
        var hiddenJob = new ProcessingJob
        {
            DocumentId = hiddenDocument.Id,
            KnowledgeSourceId = hidden.Id,
            RequestedByUserId = users[0].Id,
            ContentHash = hiddenDocument.ContentHash,
            ExtractionKey = hiddenDocument.ExtractionKey!,
            DocumentAccessVersion = 1,
            CreatedAtUtc = DateTime.UtcNow.AddMinutes(1)
        };
        hiddenJob.Finish(ProcessingFailure.AccessRevoked, [], null, hiddenJob.CreatedAtUtc);
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync(); database.Users.AddRange(users); database.Groups.AddRange(first, second);
            foreach (var user in users.Skip(1)) database.GroupMemberships.AddRange(new() { UserId = user.Id, GroupId = first.Id }, new() { UserId = user.Id, GroupId = second.Id });
            database.KnowledgeSources.AddRange(source, extra, hidden); database.Documents.AddRange(documents); database.Documents.Add(hiddenDocument);
            database.ProcessingJobs.Add(hiddenJob); await database.SaveChangesAsync();
        }
        async Task<Host> Start(AppUser? user)
        {
            var host = await Host.StartAsync(configureServices: services =>
            {
                services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
                services.AddScoped<IProcessingJobStore, EfProcessingJobStore>(); services.AddSingleton(new ApiFixtureOptions(fixtures));
            });
            if (user is not null)
            {
                using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", Body(new { username = user.Username, password = Password }));
                Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            }
            return host;
        }
        await using var admin = await Start(users[0]); await using var manager = await Start(users[1]); await using var anonymous = await Start(null);
        await Error(anonymous, HttpMethod.Get, "/api/jobs", null, 401);
        foreach (var user in users.Skip(2))
        {
            await using var host = await Start(user);
            await Error(host, HttpMethod.Get, "/api/jobs", null, 403);
            await Error(host, HttpMethod.Get, $"/api/jobs/{hiddenJob.Id}", null, 403);
            await Error(host, HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = documents[0].Id }), 403);
            await Error(host, HttpMethod.Post, "/api/admin/jobs/retry", Body(new { jobId = hiddenJob.Id }), 403);
        }
        foreach (var host in new[] { admin, manager })
        {
            using var empty = await host.SendAsync(HttpMethod.Get, "/api/jobs?limit=1");
            Assert.Empty((await empty.Content.ReadFromJsonAsync<ProcessingJobResponse[]>())!);
            foreach (var id in new[] { hiddenJob.Id, documents[0].Id, Guid.NewGuid() })
            {
                await Error(host, HttpMethod.Get, $"/api/jobs/{id}", null, 404);
                await Error(host, HttpMethod.Post, "/api/admin/jobs/retry", Body(new { jobId = id }), 404);
            }
            await Error(host, HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = hiddenDocument.Id }), 404);
            await Error(host, HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = Guid.NewGuid() }), 404);
            await Error(host, HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = documents[0].Id, knowledgeSourceId = extra.Id }), 404);
        }
        foreach (var body in new[] { "{}", Body(new { documentId = Guid.Empty }), Body(new { documentId = documents[0].Id, knowledgeSourceId = Guid.Empty }) })
            await Error(manager, HttpMethod.Post, "/api/admin/jobs", body, 400);
        using (var csrf = await manager.SendAsync(HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = documents[0].Id }), csrf: false)) Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        async Task<ProcessingJobResponse> Queue(string path, object body)
        {
            using var response = await manager.SendAsync(HttpMethod.Post, path, Body(body));
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode); Assert.False(response.Headers.Contains("X-API-Implementation"));
            var text = await response.Content.ReadAsStringAsync();
            foreach (var secret in new[] { "claimToken", "extractionKey", "requestedByUserId", "PRIVATE_FRAGMENT", "PRIVATE_PATH", Password }) Assert.DoesNotContain(secret, text);
            var job = JsonSerializer.Deserialize<ProcessingJobResponse>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.Equal($"/api/jobs/{job.Id}", response.Headers.Location!.AbsolutePath); return job;
        }
        var initial = await Queue("/api/admin/jobs", new { documentId = documents[0].Id, actorId = users[0].Id, requestedByUserId = users[0].Id });
        var other = await Queue("/api/admin/jobs", new { documentId = documents[1].Id, knowledgeSourceId = source.Id });
        await using (var database = isolated.CreateContext())
        {
            Assert.Equal(users[1].Id, (await database.ProcessingJobs.SingleAsync(job => job.Id == initial.Id)).RequestedByUserId);
            Assert.Equal(source.Id, (await database.ProcessingJobs.SingleAsync(job => job.Id == initial.Id)).KnowledgeSourceId);
            await Assert.ThrowsAsync<doc_reader.Application.Exceptions.ResourceAccessDeniedException>(() => new EfDocumentCatalogStore(database).ReadFragmentsAsync(users[1].Id, documents[0].Id, default));
        }
        foreach (var host in new[] { admin, manager })
            for (var offset = 0; offset < 2; offset++)
            {
                using var page = await host.SendAsync(HttpMethod.Get, $"/api/jobs?limit=1&offset={offset}");
                var row = Assert.Single((await page.Content.ReadFromJsonAsync<ProcessingJobResponse[]>())!);
                Assert.Equal(offset == 0 ? other.Id : initial.Id, row.Id); Assert.Equal(offset == 0 ? "true" : "false", page.Headers.GetValues("X-Has-More").Single());
            }
        await Error(manager, HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = documents[0].Id }), 409);
        await Error(manager, HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = documents[2].Id }), 409);
        await Error(manager, HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = documents[3].Id }), 409);
        await using (var database = isolated.CreateContext())
        {
            var store = new EfProcessingJobStore(database); var claim = (await store.ClaimNextAsync(default))!;
            Assert.Equal(initial.Id, claim.JobId);
            var processing = new EfDocumentProcessingStore(database, new EfDocumentCatalogStore(database), store);
            await processing.SetStageAsync(claim, ProcessingJobStage.Extracting, default);
            using (var running = await manager.SendAsync(HttpMethod.Get, $"/api/jobs/{initial.Id}"))
            {
                Assert.Contains("\"stage\":\"extracting\"", await running.Content.ReadAsStringAsync());
                Assert.Equal(doc_reader.Application.DTO.Jobs.JobStage.Extracting, (await running.Content.ReadFromJsonAsync<ProcessingJobResponse>())!.Stage);
            }
            await new ProcessingJobService(store).CompleteAsync(claim, ProcessingFailure.IndexUnavailable, [], null, null, null, default);
        }
        using (var failed = await manager.SendAsync(HttpMethod.Get, $"/api/jobs/{initial.Id}")) Assert.Equal("index_unavailable", (await failed.Content.ReadFromJsonAsync<ProcessingJobResponse>())!.Failure!.Code);
        var retry = await Queue("/api/admin/jobs/retry", new { jobId = initial.Id }); Assert.Equal(2, retry.Attempt); Assert.NotEqual(initial.Id, retry.Id);
        await Error(manager, HttpMethod.Post, "/api/admin/jobs/retry", Body(new { jobId = initial.Id }), 409);
        await using (var database = isolated.CreateContext())
        {
            var store = new EfProcessingJobStore(database); var claim = (await store.ClaimNextAsync(default))!; Assert.Equal(other.Id, claim.JobId);
            await new ProcessingJobService(store).CompleteAsync(claim, null, [ProcessingWarning.MissingLocationMetadata], 1, claim.ContentHash, claim.ExtractionKey, default);
            Assert.Equal(initial.Id, (await database.ProcessingJobs.SingleAsync(job => job.Id == retry.Id)).PreviousJobId);
        }
        using (var success = await manager.SendAsync(HttpMethod.Get, $"/api/jobs/{other.Id}"))
        {
            var job = (await success.Content.ReadFromJsonAsync<ProcessingJobResponse>())!; Assert.Null(job.Failure);
            Assert.Equal("missing_location_metadata", Assert.Single(job.Warnings).Code); Assert.Equal(doc_reader.Application.DTO.Processing.ProcessingStatus.SucceededWithWarnings, job.Status);
        }
        await Error(manager, HttpMethod.Post, "/api/admin/jobs/retry", Body(new { jobId = other.Id }), 409);
        await Queue("/api/admin/jobs", new { documentId = documents[3].Id, knowledgeSourceId = extra.Id });
        var concurrent = await Task.WhenAll(manager.SendAsync(HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = documents[4].Id })),
            admin.SendAsync(HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = documents[4].Id })));
        try { Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.Accepted); Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.Conflict); }
        finally { foreach (var response in concurrent) response.Dispose(); }
        await using (var database = isolated.CreateContext()) await database.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events ADD CONSTRAINT deny_job_audit CHECK (\"Action\" <> 'processing_job.queued') NOT VALID");
        await Error(manager, HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = documents[5].Id }), 500);
        await using (var database = isolated.CreateContext())
        {
            Assert.False(await database.ProcessingJobs.AnyAsync(job => job.DocumentId == documents[5].Id));
            await database.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events DROP CONSTRAINT deny_job_audit");
            await database.GroupMemberships.Where(member => member.UserId == users[1].Id && member.GroupId == first.Id).ExecuteDeleteAsync();
        }
        using (var retained = await manager.SendAsync(HttpMethod.Get, $"/api/jobs/{retry.Id}")) Assert.Equal(HttpStatusCode.OK, retained.StatusCode);
        await using (var database = isolated.CreateContext()) await database.GroupMemberships.Where(member => member.UserId == users[1].Id).ExecuteDeleteAsync();
        await Error(manager, HttpMethod.Get, $"/api/jobs/{retry.Id}", null, 404);
        await Error(manager, HttpMethod.Post, "/api/admin/jobs/retry", Body(new { jobId = retry.Id }), 404);
        using (var empty = await manager.SendAsync(HttpMethod.Get, "/api/jobs")) Assert.Empty((await empty.Content.ReadFromJsonAsync<ProcessingJobResponse[]>())!);
        await using (var database = isolated.CreateContext())
        {
            Assert.Null(await new EfProcessingJobStore(database).ClaimNextAsync(default));
            Assert.Equal(ProcessingFailure.AccessRevoked, (await database.ProcessingJobs.SingleAsync(job => job.Id == retry.Id)).Failure);
            database.KnowledgeSourceUserAccess.Add(new() { KnowledgeSourceId = source.Id, UserId = users[1].Id }); await database.SaveChangesAsync();
        }
        using (var direct = await manager.SendAsync(HttpMethod.Get, $"/api/jobs/{retry.Id}")) Assert.Equal(HttpStatusCode.OK, direct.StatusCode);
        await using (var database = isolated.CreateContext()) await database.DocumentKnowledgeSources.Where(link => link.DocumentId == documents[0].Id && link.KnowledgeSourceId == source.Id).ExecuteDeleteAsync();
        await Error(manager, HttpMethod.Get, $"/api/jobs/{retry.Id}", null, 404);
        await using (var database = isolated.CreateContext())
        {
            database.DocumentKnowledgeSources.Add(new() { DocumentId = documents[0].Id, KnowledgeSourceId = source.Id }); await database.SaveChangesAsync();
            await database.KnowledgeSources.Where(row => row.Id == source.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsEnabled, false));
        }
        using (var disabled = await manager.SendAsync(HttpMethod.Get, $"/api/jobs/{retry.Id}")) Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        await Error(manager, HttpMethod.Post, "/api/admin/jobs/retry", Body(new { jobId = retry.Id }), 404);
        await Error(manager, HttpMethod.Post, "/api/admin/jobs", Body(new { documentId = documents[5].Id }), 404);
        await using (var database = isolated.CreateContext()) await database.KnowledgeSourceUserAccess.Where(access => access.KnowledgeSourceId == source.Id).ExecuteDeleteAsync();
        await Error(manager, HttpMethod.Get, $"/api/jobs/{retry.Id}", null, 404); await Error(admin, HttpMethod.Get, $"/api/jobs/{retry.Id}", null, 404);
        Assert.Equal(0, manager.Generator.Calls); Assert.Equal(0, admin.Generator.Calls);
    }

    private static string Body(object value) => JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static async Task Error(Host host, HttpMethod method, string path, string? body, int status)
    {
        using var response = await host.SendAsync(method, path, body); Assert.Equal(status, (int)response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(); foreach (var secret in new[] { Password, "PRIVATE_PATH", "PRIVATE_FRAGMENT", "claimToken", "extractionKey" }) Assert.DoesNotContain(secret, text);
        using var json = JsonDocument.Parse(text); Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), json.RootElement.GetProperty("requestId").GetString());
    }
}
