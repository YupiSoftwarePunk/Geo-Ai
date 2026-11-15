using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Jobs;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Hosting;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Qdrant.Client;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;
namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDocumentProcessingTests
{
    [PostgreSqlFact]
    public async Task DocumentStatusHistoryAndRetryExposeTheActualProcessingAttempt()
    {
        await using var f = await Fixture.Start();
        using (var queued = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        using (var status = await f.Host.SendAsync(HttpMethod.Get, f.Route + "/status"))
        {
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            var value = await status.Content.ReadFromJsonAsync<doc_reader.Application.DTO.Documents.DocumentProcessingStatusResponse>();
            Assert.Equal(doc_reader.Application.DTO.Processing.ProcessingStatus.Queued, value!.LastAttempt!.Job.Status);
        }
        f.Model.Fail = true;
        await f.Process();
        using (var status = await f.Host.SendAsync(HttpMethod.Get, f.Route + "/status"))
        {
            var value = await status.Content.ReadFromJsonAsync<doc_reader.Application.DTO.Documents.DocumentProcessingStatusResponse>();
            Assert.Equal(doc_reader.Application.DTO.Processing.ProcessingStatus.Failed, value!.LastAttempt!.Job.Status);
            Assert.NotNull(value.LastAttempt.Job.Failure);
        }
        f.Model.Fail = false;
        using (var retry = await f.Host.SendAsync(HttpMethod.Post, f.Route + "/retry")) Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        using (var duplicate = await f.Host.SendAsync(HttpMethod.Post, f.Route + "/retry")) Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        await f.Process();
        using var history = await f.Host.SendAsync(HttpMethod.Get, f.Route + "/versions?limit=10");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        var versions = await history.Content.ReadFromJsonAsync<doc_reader.Application.DTO.Documents.DocumentFileVersionResponse[]>();
        var version = Assert.Single(versions!);
        Assert.True(version.IsCurrent);
        Assert.False(string.IsNullOrWhiteSpace(version.ContentHash));
        await using var db = f.Database.CreateContext();
        Assert.Equal(2, await db.ProcessingJobs.CountAsync());
    }

    [PostgreSqlFact]
    public async Task DocumentManagementEndpointsRejectKnowledgeAdministratorWithoutSourceAssignment()
    {
        await using var f = await Fixture.Start();
        await using (var db = f.Database.CreateContext())
        {
            await db.Users.Where(user => user.Id == f.Admin.Id).ExecuteUpdateAsync(change => change.SetProperty(user => user.Role, "knowledge_admin"));
        }
        // A role change invalidates the old admin cookie; obtain a session with the new role.
        using (var login = await f.Host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"admin","password":"processing-test-password"}"""))
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using (var allowed = await f.Host.SendAsync(HttpMethod.Get, f.Route + "/status"))
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        await using (var db = f.Database.CreateContext())
            await db.KnowledgeSourceUserAccess.Where(access => access.UserId == f.Admin.Id && access.KnowledgeSourceId == f.Source.Id).ExecuteDeleteAsync();
        foreach (var (method, suffix) in new[] { (HttpMethod.Get, "/status"), (HttpMethod.Get, "/versions"), (HttpMethod.Post, "/retry"), (HttpMethod.Delete, "/source") })
        {
            using var response = await f.Host.SendAsync(method, f.Route + suffix);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [PostgreSqlFact]
    public async Task SourceDeletionRejectsActiveJobsAndRetainsArchivedVersion()
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var f = await Fixture.Start();
        using (var queued = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        using (var conflict = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/source")) Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.True(File.Exists(f.Path));
        await f.Process();
        using (var deleted = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/source")) Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.False(File.Exists(f.Path));
        using (var duplicate = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/source")) Assert.Equal(HttpStatusCode.NoContent, duplicate.StatusCode);
        using (var enable = await f.Host.SendAsync(HttpMethod.Put, f.Route + "/enabled", """{"isEnabled":true}""")) Assert.Equal(HttpStatusCode.Conflict, enable.StatusCode);
        await using var db = f.Database.CreateContext();
        Assert.False((await db.Documents.SingleAsync()).IsEnabled);
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM document_version_bytes").SingleAsync());
        Assert.Single(await db.AuditEvents.Where(item => item.Action == "document.source_deleted").ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task SourceDeletionRecoversWhenProcessFailsAfterPhysicalDeletion()
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var f = await Fixture.Start();
        Guid documentId;
        await using (var db = f.Database.CreateContext()) documentId = (await db.Documents.SingleAsync()).Id;
        await using (var scope = f.Host.Services.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IDocumentProcessingStore>();
            var deleter = scope.ServiceProvider.GetRequiredService<IDocumentSourceDeleter>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteSourceAsync(f.Admin.Id, documentId, "source-crash-test", async (document, token) =>
            {
                await deleter.DeleteIfUnchangedAsync(document.Source, document.ContentHash!, token);
                throw new InvalidOperationException("Synthetic failure after physical deletion");
            }, default));
        }
        Assert.False(File.Exists(f.Path));
        await using (var scope = f.Host.Services.CreateAsyncScope())
        {
            var recovery = scope.ServiceProvider.GetRequiredService<DocumentProcessingService>();
            Assert.True(await recovery.RecoverSourceDeletionAsync(default));
            Assert.False(await recovery.RecoverSourceDeletionAsync(default));
        }
        await using var check = f.Database.CreateContext();
        Assert.Single(await check.AuditEvents.Where(item => item.Action == "document.source_deleted").ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task RegistrationAndRefreshRetainDistinctOriginalByteSnapshots()
    {
        await using var f = await Fixture.Start();
        var initialBytes = await File.ReadAllBytesAsync(f.Path);
        var nextBytes = System.Text.Encoding.UTF8.GetBytes("Новая версия геологического документа");
        await File.WriteAllBytesAsync(f.Path, nextBytes);
        using (var queued = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await f.Process();
        using (var response = await f.Host.SendAsync(HttpMethod.Get, f.Route + "/versions?limit=10"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var metadata = await response.Content.ReadFromJsonAsync<doc_reader.Application.DTO.Documents.DocumentFileVersionResponse[]>();
            Assert.Equal(2, metadata!.Length);
            Assert.Single(metadata, version => version.IsCurrent);
            Assert.Contains(metadata, version => version.SizeBytes == initialBytes.Length);
            Assert.Contains(metadata, version => version.SizeBytes == nextBytes.Length);
        }
        await using (var db = f.Database.CreateContext())
        {
            var versions = await db.Database.SqlQueryRaw<byte[]>("SELECT \"Content\" AS \"Value\" FROM document_version_bytes ORDER BY \"CreatedAtUtc\"").ToArrayAsync();
            Assert.Equal(2, versions.Length);
            Assert.Equal(initialBytes, versions[0]);
            Assert.Equal(nextBytes, versions[1]);
        }
        using (var again = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        await f.Process();
        Guid documentId;
        await using (var check = f.Database.CreateContext())
        {
            Assert.Equal(2, await check.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM document_version_bytes").SingleAsync());
            documentId = (await check.Documents.SingleAsync()).Id;
            check.DocumentUserAccess.Add(new DocumentUserAccess { DocumentId = documentId, UserId = f.Admin.Id });
            (await check.Set<SystemSettings>().SingleAsync()).MaxFileSizeBytes = 100_000_000;
            await check.SaveChangesAsync();
        }
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(initialBytes));
        var download = $"/api/documents/{documentId}/versions/{hash}/download";
        using (var response = await f.Host.SendAsync(HttpMethod.Get, download))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(initialBytes, await response.Content.ReadAsByteArrayAsync());
        }
        await using (var check = f.Database.CreateContext())
            await check.DocumentUserAccess.Where(item => item.DocumentId == documentId && item.UserId == f.Admin.Id).ExecuteDeleteAsync();
        using var denied = await f.Host.SendAsync(HttpMethod.Get, download);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    [PostgreSqlFact]
    public async Task ConfiguredVersionRetentionKeepsCurrentAndAuditsPrunedVersions()
    {
        await using var f = await Fixture.Start();
        Guid documentId;
        await using (var db = f.Database.CreateContext()) documentId = (await db.Documents.SingleAsync()).Id;
        var reader = new DocumentContentReader(f.Options, settings: TestDocumentLimits.Settings);
        var retention = f.Options with { DocumentVersionRetentionCount = 2 };
        foreach (var text in new[] { "VERSION ONE", "VERSION TWO" })
        {
            await File.WriteAllTextAsync(f.Path, text);
            var snapshot = await reader.ReadAsync("input.txt", default);
            await using var db = f.Database.CreateContext();
            await new EfDocumentCatalogStore(db, retention).RefreshAsync(f.Admin.Id, documentId, snapshot, "retention-check", default);
        }
        await using var check = f.Database.CreateContext();
        var current = (await check.Documents.SingleAsync()).ContentHash;
        var hashes = await check.Database.SqlQueryRaw<string>("SELECT \"ContentHash\" AS \"Value\" FROM document_version_bytes").ToArrayAsync();
        Assert.Equal(2, hashes.Length);
        Assert.Contains(current, hashes);
        Assert.Single(await check.AuditEvents.Where(item => item.Action == "document.versions_pruned").ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task BackgroundVersionRetentionPrunesExistingArchiveAndPreservesCurrent()
    {
        await using var f = await Fixture.Start();
        await File.WriteAllTextAsync(f.Path, "NEW VERSION FOR RETENTION");
        using (var queued = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await f.Process();
        await using (var disabledDb = f.Database.CreateContext())
            Assert.False(await new EfDocumentCatalogStore(disabledDb, f.Options with { DocumentVersionRetentionCount = null }).PruneOneVersionArchiveAsync(default));
        await using (var pruneDb = f.Database.CreateContext())
            Assert.True(await new EfDocumentCatalogStore(pruneDb, f.Options with { DocumentVersionRetentionCount = 1 }).PruneOneVersionArchiveAsync(default));
        await using var check = f.Database.CreateContext();
        var current = (await check.Documents.SingleAsync()).ContentHash;
        var hashes = await check.Database.SqlQueryRaw<string>("SELECT \"ContentHash\" AS \"Value\" FROM document_version_bytes").ToArrayAsync();
        Assert.Equal(current, Assert.Single(hashes));
        Assert.Single(await check.AuditEvents.Where(item => item.Action == "document.versions_pruned" && item.ActorUserId == null).ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task BackgroundVersionRetentionHandlesMissingCurrentSnapshotWithoutOverPruning()
    {
        await using var f = await Fixture.Start();
        foreach (var content in new[] { "ARCHIVED VERSION ONE", "ARCHIVED VERSION TWO", "CURRENT VERSION MISSING FROM ARCHIVE" })
        {
            await File.WriteAllTextAsync(f.Path, content);
            using (var queued = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
            await f.Process();
        }
        await using (var db = f.Database.CreateContext())
        {
            var document = await db.Documents.SingleAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM document_version_bytes WHERE \"DocumentId\" = {document.Id} AND \"ContentHash\" = {document.ContentHash}");
        }
        await using (var db = f.Database.CreateContext())
            Assert.True(await new EfDocumentCatalogStore(db, f.Options with { DocumentVersionRetentionCount = 2 }).PruneOneVersionArchiveAsync(default));
        await using var check = f.Database.CreateContext();
        Assert.Equal(2, await check.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM document_version_bytes").SingleAsync());
    }

    [PostgreSqlFact]
    public async Task RefreshQueuesBeforeExtractingTheSourceText()
    {
        await using var f = await Fixture.Start();
        await using var scope = f.Host.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        Guid id;
        await using (var db = f.Database.CreateContext()) id = (await db.Documents.SingleAsync()).Id;
        var service = new DocumentProcessingService(provider.GetRequiredService<IDocumentCatalogStore>(),
            provider.GetRequiredService<IDocumentProcessingStore>(), provider.GetRequiredService<IProcessingJobStore>(),
            new ForbiddenReader(), provider.GetRequiredService<IDocumentIndex>(), executor: new ImmediateInferenceExecutor());
        var result = await service.RefreshAsync(f.Admin.Id, id, f.Source.Id, "queue-before-read", default);
        Assert.Equal(doc_reader.Application.DTO.Processing.ProcessingStatus.Queued, result.Status);
        await using var check = f.Database.CreateContext();
        Assert.NotNull(await check.ProcessingJobRefreshes.SingleOrDefaultAsync(item => item.JobId == result.Id));
    }

    private sealed class ForbiddenReader : IDocumentContentReader
    {
        public Task<doc_reader.Application.Models.DocumentContentSnapshot> ReadAsync(string path, CancellationToken token) =>
            throw new InvalidOperationException("The source must not be read while queuing.");
    }

    [PostgreSqlFact]
    public async Task StoppedWorkerFencesItsClaimAndRecordsInterruption()
    {
        await using var f = await Fixture.Start();
        using var queued = await f.Refresh();
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await using var scope = f.Host.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var reader = new CancelledReader();
        var service = new DocumentProcessingService(provider.GetRequiredService<IDocumentCatalogStore>(),
            provider.GetRequiredService<IDocumentProcessingStore>(), provider.GetRequiredService<IProcessingJobStore>(),
            reader, provider.GetRequiredService<IDocumentIndex>(), executor: new ImmediateInferenceExecutor());
        using var stopping = new CancellationTokenSource();
        var processing = service.ProcessNextAsync(stopping.Token);
        await reader.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        stopping.Cancel();
        Assert.True(await processing.WaitAsync(TimeSpan.FromSeconds(15)));
        await using var db = f.Database.CreateContext();
        var job = await db.ProcessingJobs.SingleAsync();
        Assert.Equal(ProcessingJobState.Failed, job.Status);
        Assert.Equal(ProcessingFailure.ProcessingFailed, job.Failure);
        var audit = await db.AuditEvents.SingleAsync(row => row.EntityType == "processing_job" && row.Action == "processing_job.failed");
        Assert.Contains("WorkerStopping", audit.Changes);
    }

    [PostgreSqlFact]
    public async Task ExpiredDeadlineIsAuditedSeparatelyFromWorkerShutdown()
    {
        await using var f = await Fixture.Start();
        using var queued = await f.Refresh();
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await using var scope = f.Host.Services.CreateAsyncScope();
        await using var claimingDb = f.Database.CreateContext();
        var provider = scope.ServiceProvider;
        var jobs = new EfProcessingJobStore(claimingDb, new SystemAdministrationTests.Mutable { Value = new(null, 1, null) });
        var service = new DocumentProcessingService(provider.GetRequiredService<IDocumentCatalogStore>(),
            provider.GetRequiredService<IDocumentProcessingStore>(), jobs, new CancelledReader(), provider.GetRequiredService<IDocumentIndex>(), executor: new ImmediateInferenceExecutor());
        Assert.True(await service.ProcessNextAsync(default).WaitAsync(TimeSpan.FromSeconds(15)));
        await using var db = f.Database.CreateContext();
        var audit = await db.AuditEvents.SingleAsync(row => row.EntityType == "processing_job" && row.Action == "processing_job.failed");
        Assert.Contains("DeadlineExceeded", audit.Changes);
    }

    private sealed class CancelledReader : IDocumentContentReader
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<doc_reader.Application.Models.DocumentContentSnapshot> ReadAsync(string path, CancellationToken token)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("Unreachable");
        }
    }

    [PostgreSqlFact]
    public async Task UnexpectedReaderFailureIsNotReportedAsExtractionFailure()
    {
        await using var f = await Fixture.Start();
        using var queued = await f.Refresh();
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await using var scope = f.Host.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var service = new DocumentProcessingService(provider.GetRequiredService<IDocumentCatalogStore>(),
            provider.GetRequiredService<IDocumentProcessingStore>(), provider.GetRequiredService<IProcessingJobStore>(),
            new ForbiddenReader(), provider.GetRequiredService<IDocumentIndex>(), executor: new ImmediateInferenceExecutor());
        Assert.True(await service.ProcessNextAsync(default));
        await using var db = f.Database.CreateContext();
        Assert.Equal(ProcessingFailure.ProcessingFailed, (await db.ProcessingJobs.SingleAsync()).Failure);
    }

    [PostgreSqlFact]
    public async Task IndexRemovalDoesNotRequireAnInferenceSlot()
    {
        await using var f = await Fixture.Start();
        var executor = f.Host.Services.GetRequiredService<IInferenceExecutor>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new System.Collections.Concurrent.ConcurrentBag<TaskCompletionSource>();
        var held = Enumerable.Range(0, f.Options.InferenceRequests.MaxConcurrentRequests).Select(_ =>
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            entered.Add(started);
            return executor.ExecuteAsync(async token => { started.TrySetResult(); await release.Task.WaitAsync(token); return true; }, default);
        }).ToArray();
        try
        {
            await Task.WhenAll(entered.Select(value => value.Task)).WaitAsync(TimeSpan.FromSeconds(15));
            using var remove = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/index").WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        }
        finally { release.TrySetResult(); await Task.WhenAll(held); }
    }

    [PostgreSqlFact]
    public async Task RefreshProcessesRegisteredDocumentWithoutPreviousFragments()
    {
        await using var f = await Fixture.Start();
        await using (var db = f.Database.CreateContext())
        {
            await db.DocumentFragments.ExecuteDeleteAsync();
            await db.Documents.ExecuteUpdateAsync(update => update.SetProperty(document => document.ExtractionKey, (string?)null));
        }
        using var queued = await f.Refresh();
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await using (var before = f.Database.CreateContext())
            Assert.Null((await before.ProcessingJobs.SingleAsync()).ExtractionKey);
        await f.Process();
        await using var check = f.Database.CreateContext();
        Assert.Equal(ProcessingJobState.Succeeded, (await check.ProcessingJobs.SingleAsync()).Status);
        Assert.NotNull((await check.Documents.SingleAsync()).ExtractionKey);
        Assert.NotEmpty(await check.DocumentFragments.ToArrayAsync());
        Assert.True(await f.Vectors.CountAsync(f.Collection) > 0);
    }

    [PostgreSqlFact]
    public async Task RepeatedRefreshOfUnchangedFileKeepsVersionAndPointIds()
    {
        await using var f = await Fixture.Start();
        await File.WriteAllTextAsync(f.Path, string.Concat(Enumerable.Repeat("Русский текст геологического отчёта. ", 200)));
        using (var first = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await f.Process();
        long version;
        await using (var db = f.Database.CreateContext())
        {
            Assert.Equal(ProcessingJobState.Succeeded, (await db.ProcessingJobs.SingleAsync()).Status);
            version = (await db.Documents.SingleAsync()).AccessVersion;
        }
        var firstPoints = await f.Vectors.QueryAsync(f.Collection, new float[] { 1, 0, 0, 0 }, limit: 100, payloadSelector: true);
        Assert.True(firstPoints.Count > 1);
        var ids = firstPoints.Select(point => point.Id.Uuid).Order().ToArray();

        using (var second = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        await f.Process();
        await using (var db = f.Database.CreateContext())
        {
            Assert.Equal(version, (await db.Documents.SingleAsync()).AccessVersion);
            Assert.Equal(2, await db.ProcessingJobs.CountAsync(job => job.Status == ProcessingJobState.Succeeded));
        }
        var secondPoints = await f.Vectors.QueryAsync(f.Collection, new float[] { 1, 0, 0, 0 }, limit: 100, payloadSelector: true);
        Assert.Equal(ids, secondPoints.Select(point => point.Id.Uuid).Order().ToArray());
        Assert.Equal((ulong)ids.Length, await f.Vectors.CountAsync(f.Collection));
    }

    [PostgreSqlFact]
    public async Task RefreshOfChangedFileStillChangesVersionAndReplacesOldPoints()
    {
        await using var f = await Fixture.Start();
        using (var first = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await f.Process();
        long version;
        await using (var db = f.Database.CreateContext()) version = (await db.Documents.SingleAsync()).AccessVersion;
        var before = Assert.Single(await f.Vectors.QueryAsync(f.Collection, new float[] { 1, 0, 0, 0 }, payloadSelector: true)).Id.Uuid;
        await File.WriteAllTextAsync(f.Path, "Изменённый геологический документ");
        using (var second = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        await f.Process();
        await using (var db = f.Database.CreateContext()) Assert.True((await db.Documents.SingleAsync()).AccessVersion > version);
        var after = Assert.Single(await f.Vectors.QueryAsync(f.Collection, new float[] { 1, 0, 0, 0 }, payloadSelector: true));
        Assert.NotEqual(before, after.Id.Uuid);
        Assert.Equal(1UL, await f.Vectors.CountAsync(f.Collection));
    }

    [PostgreSqlFact]
    public async Task FailedMiddleBatchIsNotSearchableAndRetryRepairsIndex()
    {
        await using var f = await Fixture.Start();
        using (var initial = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, initial.StatusCode);
        await f.Process();
        await File.WriteAllTextAsync(f.Path, string.Concat(Enumerable.Repeat("Геологический фрагмент. ", 1000)));
        var calls = 0;
        f.Model.Before = () => ++calls == 2 ? Task.FromException(new InvalidOperationException("synthetic embedding failure")) : Task.CompletedTask;
        using (var refresh = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, refresh.StatusCode);
        await f.Process();
        Guid failedId;
        doc_reader.Application.Models.SourceDocument document;
        await using (var db = f.Database.CreateContext())
        {
            var failure = await db.ProcessingJobs.SingleAsync(job => job.Status == ProcessingJobState.Failed);
            Assert.Equal(ProcessingFailure.EmbeddingUnavailable, failure.Failure);
            failedId = failure.Id;
            var row = await db.Documents.Include(item => item.Users).Include(item => item.Groups).Include(item => item.KnowledgeSources).AsSplitQuery().SingleAsync();
            var fragments = await db.DocumentFragments.OrderBy(item => item.Ordinal).ToArrayAsync();
            Assert.True(fragments.Length > f.Options.Rag.EmbeddingBatchSize);
            document = new(row.RelativePath, string.Join("\n", fragments.Select(item => item.Text)), row.Id, row.ContentHash, row.AccessVersion,
                Fragments: fragments.Select(item => new doc_reader.Application.Models.SourceFragment(item.Text, item.Ordinal, item.Id, item.Page, item.Section, item.Origin)).ToArray(),
                ExtractionKey: row.ExtractionKey, ModifiedAtUtc: row.ModifiedAtUtc,
                IndexAccess: doc_reader.Application.Models.DocumentIndexAccessSnapshot.From(row));
        }
        f.Model.Before = null;
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(f.Options with { Vector = new(f.Collection, 4) }), f.Model, new AllowedScope(), f.Vectors);
        var before = await f.Vectors.CountAsync(f.Collection);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.AnswerInConversationAsync("question", [], true, [document]));
        Assert.Equal(before, await f.Vectors.CountAsync(f.Collection));
        using (var retry = await f.Host.SendAsync(HttpMethod.Post, "/api/admin/jobs/retry", JsonSerializer.Serialize(new { jobId = failedId })))
            Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        await f.Process();
        await using (var db = f.Database.CreateContext())
            Assert.Equal(2, await db.ProcessingJobs.CountAsync(job => job.Status == ProcessingJobState.Succeeded));
        Assert.Equal((ulong)document.Fragments!.Count, await f.Vectors.CountAsync(f.Collection));
    }

    [PostgreSqlFact]
    public async Task ReindexingRussianDocumentKeepsPointIdsMetadataAndAccessSnapshot()
    {
        await using var f = await Fixture.Start();
        Guid documentId; Guid readerId;
        await using (var db = f.Database.CreateContext())
        {
            documentId = (await db.Documents.SingleAsync()).Id;
            readerId = (await db.Users.SingleAsync(user => user.Username == "reader")).Id;
        }
        var fragments = Enumerable.Range(0, 7).Select(i => new doc_reader.Application.Models.SourceFragment(
            string.Concat(Enumerable.Repeat($"Русский текст фрагмента {i}. ", 100)), i, Guid.NewGuid(), i + 1, "Геологический раздел")).ToArray();
        var document = new doc_reader.Application.Models.SourceDocument("input.txt", "", documentId, new string('a', 64), 1,
            Fragments: fragments, ExtractionKey: new string('b', 64),
            IndexAccess: new(readerId, [readerId], [], [f.Source.Id]));
        var options = f.Options with { Vector = new(f.Collection, 4), Rag = f.Options.Rag with { EmbeddingBatchSize = 2 } };
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(options), f.Model, f.Vectors);

        await pipeline.IndexAsync(document, _ => Task.CompletedTask, default);
        var first = await f.Vectors.QueryAsync(f.Collection, new float[] { 1, 0, 0, 0 }, limit: 10, payloadSelector: true);
        Assert.Equal(7, first.Count);
        Assert.All(first, point =>
        {
            Assert.Equal(documentId.ToString(), point.Payload["document_id"].StringValue);
            Assert.Equal("Геологический раздел", point.Payload["section"].StringValue);
            Assert.Equal(document.ContentHash, point.Payload["content_hash"].StringValue);
            Assert.Contains(point.Payload["page"].IntegerValue, Enumerable.Range(1, 7).Select(i => (long)i));
            Assert.Contains(point.Payload["direct_user_ids"].ListValue.Values, value => value.StringValue == readerId.ToString());
            Assert.Contains(point.Payload["knowledge_source_ids"].ListValue.Values, value => value.StringValue == f.Source.Id.ToString());
        });
        var ids = first.Select(point => point.Id.Uuid).Order().ToArray();
        await pipeline.IndexAsync(document, _ => Task.CompletedTask, default);
        var second = await f.Vectors.QueryAsync(f.Collection, new float[] { 1, 0, 0, 0 }, limit: 10, payloadSelector: true);
        Assert.Equal(7UL, await f.Vectors.CountAsync(f.Collection));
        Assert.Equal(ids, second.Select(point => point.Id.Uuid).Order().ToArray());
    }

    [PostgreSqlFact]
    public async Task RealQdrantRejectsIncompatibleCollectionBeforeIndexing()
    {
        await using var f = await Fixture.Start();
        await f.Vectors.CreateCollectionAsync(f.Collection, new Qdrant.Client.Grpc.VectorParams
        { Size = 5, Distance = Qdrant.Client.Grpc.Distance.Cosine });
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(f.Options with { Vector = new(f.Collection, 4) }), f.Model, f.Vectors);
        var error = await Assert.ThrowsAsync<doc_reader.Application.Exceptions.DocumentIndexException>(() =>
            pipeline.IndexAsync(new("input.txt", "Геологический документ"), _ => Task.CompletedTask, default));
        Assert.Equal(ProcessingFailure.IndexUnavailable, error.Failure);
        Assert.Equal(0UL, await f.Vectors.CountAsync(f.Collection));
        Assert.Equal(5UL, (await f.Vectors.GetCollectionInfoAsync(f.Collection)).Config.Params.VectorsConfig.Params.Size);
    }

    [PostgreSqlFact]
    public Task StructuredCsvFlowsThroughWorkerAndQdrant() => StructuredTablesFlowThroughRefreshDatabaseWorkerAndQdrant("input.csv", "ПР-03", "2.65");

    [PostgreSqlFact]
    public Task StructuredXlsxFlowsThroughWorkerAndQdrant() => StructuredTablesFlowThroughRefreshDatabaseWorkerAndQdrant("input.xlsx", "ЛБ-09", "17");

    private static async Task StructuredTablesFlowThroughRefreshDatabaseWorkerAndQdrant(string file, string identifier, string value)
    {
        await using var f = await Fixture.Start(spreadsheet: true);
        var path = System.IO.Path.Combine(f.Options.Storage.DocumentRoot, file);
        if (file.EndsWith(".csv", StringComparison.Ordinal)) await File.WriteAllTextAsync(path, "Проба;Плотность\nПР-03;2.65");
        else File.Copy(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG", "laboratory.xlsx"), path);
        await using (var db = f.Database.CreateContext())
            await db.Documents.ExecuteUpdateAsync(update => update.SetProperty(document => document.RelativePath, file));
        using var response = await f.Refresh();
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await f.Process();
        await using (var db = f.Database.CreateContext())
        {
            var document = await db.Documents.SingleAsync();
            Assert.NotNull(document.SpreadsheetData);
            Assert.Contains(value, document.SpreadsheetData);
            var fragments = await db.DocumentFragments.ToArrayAsync();
            Assert.Contains(fragments, fragment => fragment.Text.Contains(identifier) && fragment.Text.Contains(value) &&
                fragment.Origin!.Table!.StartRow == 2);
            Assert.Equal(ProcessingJobState.Succeeded, (await db.ProcessingJobs.SingleAsync()).Status);
        }
        Assert.True(await f.Vectors.CountAsync(f.Collection) > 0);
    }

    [PostgreSqlFact]
    public async Task OcrWarningReachesHttpWorkerAndPersistedMetadataWithoutIndexingImageOnly()
    {
        await using var f = await Fixture.Start();
        var path = System.IO.Path.Combine(f.Options.Storage.DocumentRoot, "input.pdf");
        await File.WriteAllBytesAsync(path, PdfOcrDetectionTests.BuildPdf(false, true));
        await using (var db = f.Database.CreateContext())
            await db.Documents.ExecuteUpdateAsync(update => update.SetProperty(document => document.RelativePath, "input.pdf"));
        using (var response = await f.Refresh())
        {
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            await f.Process();
            using var firstResult = await f.Host.SendAsync(HttpMethod.Get, response.Headers.Location!.PathAndQuery);
            var body = await firstResult.Content.ReadAsStringAsync();
            Assert.Contains("possible_ocr_required", body); Assert.DoesNotContain(path, body);
        }
        await using (var db = f.Database.CreateContext()) Assert.Equal(ProcessingJobState.Failed, (await db.ProcessingJobs.SingleAsync()).Status);
        Assert.False(await f.Vectors.CollectionExistsAsync(f.Collection));
        await File.WriteAllBytesAsync(path, PdfOcrDetectionTests.BuildPdf(true, true, blankPage: true));
        using var refresh = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, refresh.StatusCode);
        await f.Process();
        await using (var db = f.Database.CreateContext())
        {
            var document = await db.Documents.SingleAsync();
            var diagnostic = Assert.Single(document.Extraction!.Warnings);
            Assert.Equal("PossibleOcrRequired", diagnostic.Code); Assert.Equal(3, diagnostic.Page);
            var job = await db.ProcessingJobs.OrderByDescending(item => item.Attempt).FirstAsync();
            Assert.Equal(ProcessingJobState.SucceededWithWarnings, job.Status);
            Assert.Equal("PossibleOcrRequired", Assert.Single(job.Warnings));
            Assert.Equal(2, (await db.DocumentFragments.SingleAsync()).Page);
        }
        using var result = await f.Host.SendAsync(HttpMethod.Get, refresh.Headers.Location!.PathAndQuery);
        Assert.Contains("possible_ocr_required", await result.Content.ReadAsStringAsync());
        Assert.Equal(1UL, await f.Vectors.CountAsync(f.Collection));
        using (var again = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        await File.WriteAllBytesAsync(path, PdfOcrDetectionTests.BuildPdf(false, true));
        await f.Process();
        await using (var db = f.Database.CreateContext())
        {
            var failure = await db.ProcessingJobs.OrderByDescending(job => job.Attempt).FirstAsync();
            Assert.Equal(ProcessingJobState.Failed, failure.Status);
            Assert.Equal(ProcessingFailure.PossibleOcrRequired, failure.Failure);
        }
        await using (var db = f.Database.CreateContext())
        {
            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20261106114232_DocumentExtractionMetadata"));
            Assert.Equal("23514", error.SqlState);
        }
        await using (var db = f.Database.CreateContext())
        {
            await db.Database.MigrateAsync();
            Assert.Equal("PossibleOcrRequired", Assert.Single((await db.ProcessingJobs.SingleAsync(job => job.Status == ProcessingJobState.SucceededWithWarnings)).Warnings));
        }
    }
    [PostgreSqlFact]
    public async Task PdfAfterBlankPagesKeepsPhysicalPageInDatabaseAndVectorPayload()
    {
        await using var f = await Fixture.Start();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        builder.AddPage(200, 200); builder.AddPage(200, 200);
        builder.AddPage(200, 200).AddText("THIRD_PAGE_EVIDENCE", 12, new UglyToad.PdfPig.Core.PdfPoint(20, 100), font);
        await File.WriteAllBytesAsync(System.IO.Path.Combine(f.Options.Storage.DocumentRoot, "input.pdf"), builder.Build());
        await using (var db = f.Database.CreateContext())
            await db.Documents.ExecuteUpdateAsync(update => update.SetProperty(document => document.RelativePath, "input.pdf"));
        using var refresh = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, refresh.StatusCode);
        await f.Process();
        await using (var db = f.Database.CreateContext())
        {
            var fragment = await db.DocumentFragments.SingleAsync();
            Assert.Equal(3, fragment.Page);
            Assert.Contains("THIRD_PAGE_EVIDENCE", fragment.Text);
            Assert.Equal(ProcessingJobState.Succeeded, (await db.ProcessingJobs.SingleAsync()).Status);
        }
        var point = Assert.Single(await f.Vectors.QueryAsync(f.Collection, new float[] { 1, 0, 0, 0 }, payloadSelector: true));
        Assert.Equal(3, point.Payload["page"].IntegerValue);
    }

    [PostgreSqlFact]
    public async Task EmptyAndInvalidFilesFailAsynchronouslyWithoutReplacingSavedSnapshot()
    {
        await using var f = await Fixture.Start();
        string hash; Guid[] ids;
        await using (var db = f.Database.CreateContext())
        {
            hash = (await db.Documents.SingleAsync()).ContentHash;
            ids = await db.DocumentFragments.Select(fragment => fragment.Id).ToArrayAsync();
        }
        await File.WriteAllTextAsync(f.Path, " \n\t");
        using (var empty = await f.Refresh())
        {
            Assert.Equal(HttpStatusCode.Accepted, empty.StatusCode);
            await f.Process();
            using var result = await f.Host.SendAsync(HttpMethod.Get, empty.Headers.Location!.PathAndQuery);
            Assert.Contains("no_readable_text", await result.Content.ReadAsStringAsync());
        }
        await File.WriteAllBytesAsync(f.Path, [0xc3, 0x28]);
        using (var invalid = await f.Refresh())
        {
            Assert.Equal(HttpStatusCode.Accepted, invalid.StatusCode);
            await f.Process();
            using var result = await f.Host.SendAsync(HttpMethod.Get, invalid.Headers.Location!.PathAndQuery);
            var body = await result.Content.ReadAsStringAsync();
            Assert.Contains("extraction_failed", body);
            Assert.DoesNotContain(f.Path, body);
            Assert.DoesNotContain("stackTrace", body, StringComparison.OrdinalIgnoreCase);
        }
        await using var check = f.Database.CreateContext();
        Assert.Equal(hash, (await check.Documents.SingleAsync()).ContentHash);
        Assert.Equal(ids, await check.DocumentFragments.Select(fragment => fragment.Id).ToArrayAsync());
        Assert.Equal(2, await check.ProcessingJobs.CountAsync(job => job.Status == ProcessingJobState.Failed));
        Assert.False(await f.Vectors.CollectionExistsAsync(f.Collection));
    }

    [PostgreSqlFact]
    public async Task WorkerReportsExtractionWarningsAndIndexesOnlyAfterValidSnapshot()
    {
        await using var f = await Fixture.Start();
        using var queued = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await using var scope = f.Host.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var service = new DocumentProcessingService(provider.GetRequiredService<IDocumentCatalogStore>(),
            provider.GetRequiredService<IDocumentProcessingStore>(), provider.GetRequiredService<IProcessingJobStore>(),
            new WarningReader(provider.GetRequiredService<IDocumentContentReader>()), provider.GetRequiredService<IDocumentIndex>(), executor: new ImmediateInferenceExecutor());
        Assert.True(await service.ProcessNextAsync(default));
        await using var db = f.Database.CreateContext(); var job = await db.ProcessingJobs.SingleAsync();
        Assert.Equal(ProcessingJobState.SucceededWithWarnings, job.Status);
        Assert.Equal(new[] { "ExtractionWarning", "MissingLocationMetadata" }, job.Warnings);
        Assert.Equal(1UL, await f.Vectors.CountAsync(f.Collection));
    }

    private sealed class WarningReader(IDocumentContentReader inner) : IDocumentContentReader
    {
        public async Task<doc_reader.Application.Models.DocumentContentSnapshot> ReadAsync(string path, CancellationToken token)
        {
            var snapshot = await inner.ReadAsync(path, token);
            return snapshot with { Extraction = snapshot.Extraction! with { Warnings = [new("LegacyEncodingUsed", null), new("MissingLocationMetadata", 0)] } };
        }
    }

    [PostgreSqlFact]
    public async Task EmptySnapshotCannotProduceSuccessfulJobOrIndex()
    {
        await using var f = await Fixture.Start();
        using var queued = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await using var scope = f.Host.Services.CreateAsyncScope(); var provider = scope.ServiceProvider;
        var service = new DocumentProcessingService(provider.GetRequiredService<IDocumentCatalogStore>(),
            provider.GetRequiredService<IDocumentProcessingStore>(), provider.GetRequiredService<IProcessingJobStore>(),
            new EmptyReader(provider.GetRequiredService<IDocumentContentReader>()), provider.GetRequiredService<IDocumentIndex>(), executor: new ImmediateInferenceExecutor());
        Assert.True(await service.ProcessNextAsync(default));
        await using var db = f.Database.CreateContext(); var job = await db.ProcessingJobs.SingleAsync();
        Assert.Equal(ProcessingJobState.Failed, job.Status);
        Assert.Equal(ProcessingFailure.NoReadableText, job.Failure);
        Assert.False(await f.Vectors.CollectionExistsAsync(f.Collection));
    }

    private sealed class EmptyReader(IDocumentContentReader inner) : IDocumentContentReader
    {
        public async Task<doc_reader.Application.Models.DocumentContentSnapshot> ReadAsync(string path, CancellationToken token) =>
            (await inner.ReadAsync(path, token)) with { Text = "", Fragments = [] };
    }

    [PostgreSqlFact]
    public async Task WorkerReadsStoredFragmentCoordinatesAndPersistsThemInQdrant()
    {
        await using var f = await Fixture.Start();
        using var refresh = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, refresh.StatusCode);
        await using var scope = f.Host.Services.CreateAsyncScope();
        var jobs = scope.ServiceProvider.GetRequiredService<IProcessingJobStore>();
        var claim = (await jobs.ClaimNextAsync(default))!;
        await using (var db = f.Database.CreateContext())
        {
            var fragment = await db.DocumentFragments.SingleAsync();
            fragment.Page = 3; fragment.Section = "Раздел"; await db.SaveChangesAsync();
        }
        var store = scope.ServiceProvider.GetRequiredService<IDocumentProcessingStore>();
        var document = await store.ReadWorkAsync(claim, default);
        var typed = Assert.Single(document.Fragments!);
        Assert.Equal(3, typed.Page); Assert.Equal("Раздел", typed.Section);
        await using (var db = f.Database.CreateContext()) Assert.Equal((await db.DocumentFragments.SingleAsync()).Id, typed.FragmentId);
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(f.Options with { Vector = new(f.Collection, 4) }), f.Model, f.Vectors);
        await pipeline.IndexAsync(document, token => store.ValidateWorkAsync(claim, token), default);
        var point = Assert.Single(await f.Vectors.QueryAsync(f.Collection, new float[] { 1, 0, 0, 0 }, payloadSelector: true));
        Assert.Equal(typed.FragmentId.ToString(), point.Payload["fragment_id"].StringValue);
        Assert.Equal(3, point.Payload["page"].IntegerValue);
        Assert.Equal("Раздел", point.Payload["section"].StringValue);
        Assert.Equal(document.ContentHash, point.Payload["content_hash"].StringValue);
        Assert.Equal(document.ExtractionKey, point.Payload["extraction_key"].StringValue);
    }

    [PostgreSqlFact]
    public async Task RefreshIsQueuedThenHostedWorkerIndexesAndDeletePreservesTheFileAndAcl()
    {
        await using var f = await Fixture.Start();
        string originalHash;
        await using (var before = f.Database.CreateContext()) originalHash = (await before.Documents.SingleAsync()).ContentHash;
        await File.WriteAllTextAsync(f.Path, "UPDATED_RUSSIAN_Документ");
        using var refresh = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, refresh.StatusCode);
        var job = (await refresh.Content.ReadFromJsonAsync<ProcessingJobResponse>())!;
        Assert.NotNull(refresh.Headers.Location); Assert.DoesNotContain("claimToken", await refresh.Content.ReadAsStringAsync());
        await using (var queued = f.Database.CreateContext())
        {
            Assert.Equal(originalHash, (await queued.Documents.SingleAsync()).ContentHash);
            Assert.Equal(ProcessingJobState.Queued, (await queued.ProcessingJobs.SingleAsync()).Status);
            Assert.Null((await queued.ProcessingJobRefreshes.SingleAsync()).ContentHash);
        }
        using var worker = new DocumentProcessingWorker(f.Host.Services.GetRequiredService<IServiceScopeFactory>(), f.Options, NullLogger<DocumentProcessingWorker>.Instance);
        await worker.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (true)
            {
                await using var db = f.Database.CreateContext();
                var current = await db.ProcessingJobs.SingleAsync();
                if (current.Status is not (ProcessingJobState.Queued or ProcessingJobState.Processing)) { Assert.Equal(ProcessingJobState.Succeeded, current.Status); Assert.Equal(1, current.IndexedFragments); break; }
                await Task.Delay(25, timeout.Token);
            }
        }
        finally { await worker.StopAsync(default); }
        Assert.Equal(1UL, await f.Vectors.CountAsync(f.Collection));
        using var get = await f.Host.SendAsync(HttpMethod.Get, refresh.Headers.Location!.PathAndQuery); Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        using var remove = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/index"); Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        Assert.Equal(0UL, await f.Vectors.CountAsync(f.Collection));
        using var repeat = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/index"); Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        await using var check = f.Database.CreateContext(); var document = await check.Documents.SingleAsync();
        Assert.True(document.IsEnabled); Assert.Single(await check.DocumentFragments.ToArrayAsync()); Assert.Single(await check.DocumentUserAccess.ToArrayAsync());
        Assert.Equal("UPDATED_RUSSIAN_Документ", await File.ReadAllTextAsync(f.Path));
        Assert.Equal(2, await check.AuditEvents.CountAsync(entry => entry.Action == "document.index_removed"));
        Assert.DoesNotContain("PRIVATE_INFERENCE_ERROR", await get.Content.ReadAsStringAsync());
    }

    [PostgreSqlFact]
    public async Task FailedRefreshCanBeRetriedWithTheSameInputSnapshot()
    {
        await using var f = await Fixture.Start();
        f.Model.Fail = true;
        using var initial = await f.Refresh();
        Assert.Equal(HttpStatusCode.Accepted, initial.StatusCode);
        var first = (await initial.Content.ReadFromJsonAsync<ProcessingJobResponse>())!;
        await f.Process();
        await using (var db = f.Database.CreateContext())
            Assert.Equal(ProcessingFailure.EmbeddingUnavailable, (await db.ProcessingJobs.SingleAsync()).Failure);
        f.Model.Fail = false;
        using var retry = await f.Host.SendAsync(HttpMethod.Post, "/api/admin/jobs/retry", JsonSerializer.Serialize(new { jobId = first.Id }));
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        var second = (await retry.Content.ReadFromJsonAsync<ProcessingJobResponse>())!;
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, second.Attempt);
        await f.Process();
        await using var check = f.Database.CreateContext();
        Assert.Equal(ProcessingJobState.Succeeded, (await check.ProcessingJobs.SingleAsync(job => job.Id == second.Id)).Status);
        var snapshots = await check.ProcessingJobRefreshes.OrderBy(item => item.JobId).ToArrayAsync();
        Assert.Equal(2, snapshots.Length);
        Assert.Equal(snapshots[0].InputContentHash, snapshots[1].InputContentHash);
    }

    [PostgreSqlFact]
    public async Task FileChangedDuringIndexingCannotProduceSuccess()
    {
        await using var f = await Fixture.Start();
        await File.WriteAllTextAsync(f.Path, "QUEUED_CONTENT");
        using var queued = await f.Refresh();
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        f.Model.Before = () => File.WriteAllTextAsync(f.Path, "MODIFIED_DURING_INDEXING");
        await f.Process();
        await using var check = f.Database.CreateContext();
        var job = await check.ProcessingJobs.SingleAsync();
        Assert.Equal(ProcessingJobState.Failed, job.Status);
        Assert.Equal(ProcessingFailure.DocumentChanged, job.Failure);
    }

    [PostgreSqlFact]
    public async Task ActiveJobConflictRollsBackRefreshAndRuntimeFailureHasATerminalStatus()
    {
        await using var f = await Fixture.Start(); using var first = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        string hash; long version;
        await using (var db = f.Database.CreateContext()) { var doc = await db.Documents.SingleAsync(); hash = doc.ContentHash; version = doc.AccessVersion; }
        await File.WriteAllTextAsync(f.Path, "SECOND_CONTENT");
        using var conflict = await f.Refresh(); Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        await using (var db = f.Database.CreateContext()) { var doc = await db.Documents.SingleAsync(); Assert.Equal(hash, doc.ContentHash); Assert.Equal(version, doc.AccessVersion); Assert.Single(await db.ProcessingJobs.ToArrayAsync()); }
        await f.Process();
        await using (var db = f.Database.CreateContext()) Assert.Equal(ProcessingFailure.DocumentChanged, (await db.ProcessingJobs.SingleAsync()).Failure);
        f.Model.Fail = true; using var retry = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        await f.Process();
        await using var check = f.Database.CreateContext(); var last = await check.ProcessingJobs.OrderByDescending(job => job.Attempt).FirstAsync();
        Assert.Equal(ProcessingJobState.Failed, last.Status); Assert.Equal(ProcessingFailure.EmbeddingUnavailable, last.Failure);
        Assert.NotNull(last.FinishedAtUtc);
    }

    [PostgreSqlFact]
    public async Task RevocationBeforeUpsertAndDeletionFencePreventStaleIndexWrites()
    {
        await using var f = await Fixture.Start();
        using var queued = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        f.Model.Before = async () => { await using var db = f.Database.CreateContext(); await db.KnowledgeSourceUserAccess.ExecuteDeleteAsync(); };
        await f.Process();
        await using (var check = f.Database.CreateContext()) Assert.Equal(ProcessingFailure.AccessRevoked, (await check.ProcessingJobs.SingleAsync()).Failure);
        Assert.Equal(0UL, await f.Vectors.CountAsync(f.Collection));
        f.Model.Before = null;
        await using (var db = f.Database.CreateContext()) { db.KnowledgeSourceUserAccess.Add(new() { KnowledgeSourceId = f.Source.Id, UserId = f.Admin.Id }); await db.SaveChangesAsync(); }
        using var second = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        using var remove = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/index"); Assert.Equal(HttpStatusCode.Conflict, remove.StatusCode);
        await f.Process();
        using var removeAfterProcessing = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/index"); Assert.Equal(HttpStatusCode.NoContent, removeAfterProcessing.StatusCode);
        await using var final = f.Database.CreateContext(); Assert.Equal(ProcessingJobState.Succeeded, (await final.ProcessingJobs.OrderByDescending(job => job.Attempt).FirstAsync()).Status);
        Assert.Equal(0UL, await f.Vectors.CountAsync(f.Collection));
    }

    [PostgreSqlFact]
    public async Task ExpiredClaimsFailAndCannotPublishALaterSuccess()
    {
        await using var f = await Fixture.Start(); using var response = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await using var scope = f.Host.Services.CreateAsyncScope();
        await using var claimingDatabase = f.Database.CreateContext();
        var jobs = new EfProcessingJobStore(claimingDatabase, new SystemAdministrationTests.Mutable { Value = new(null, 1, null) });
        var claim = (await jobs.ClaimNextAsync(default))!;
        await f.Database.AssertDatabaseErrorAsync(db => db.ProcessingJobs.ExecuteUpdateAsync(update => update.SetProperty(job => job.DeadlineAtUtc, DateTime.UtcNow.AddSeconds(-1))), Npgsql.PostgresErrorCodes.CheckViolation);
        await Task.Delay(TimeSpan.FromSeconds(1.1));
        await scope.ServiceProvider.GetRequiredService<IDocumentProcessingStore>().RecoverExpiredAsync(DateTime.UtcNow.AddSeconds(1), default);
        var result = await jobs.CompleteAsync(claim, null, [], 1, claim.ContentHash, claim.ExtractionKey, default);
        Assert.Equal(ProcessingJobState.Failed, result.Status); Assert.Equal(ProcessingFailure.ProcessingFailed, result.Failure);
    }

    [PostgreSqlFact]
    public async Task IndexRemovalSerializesConcurrentRefreshUntilVectorDeleteCompletes()
    {
        await using var f = await Fixture.Start();
        using (var initial = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, initial.StatusCode);
        await f.Process();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var index = (IndexProxy)f.Host.Services.GetRequiredService<IDocumentIndex>();
        index.BeforeRemove = async () => { entered.TrySetResult(); await release.Task; };
        var removal = f.Host.SendAsync(HttpMethod.Delete, f.Route + "/index");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var refresh = f.Refresh();
            Assert.NotSame(refresh, await Task.WhenAny(refresh, Task.Delay(250)));
            release.TrySetResult();
            using var removed = await removal;
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            using var queued = await refresh;
            // The pre-lock snapshot may be stale after removal; either it queues against
            // the new version or it must fail closed and be retried by the caller.
            Assert.Contains(queued.StatusCode, new[] { HttpStatusCode.Accepted, HttpStatusCode.Conflict });
        }
        finally { release.TrySetResult(); index.BeforeRemove = null; }
    }

    [PostgreSqlFact]
    public async Task IndexDeletionFollowedByFailureIsRecoveredBeforeRefresh()
    {
        await using var f = await Fixture.Start();
        using (var first = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await f.Process();
        Assert.True(await f.Vectors.CountAsync(f.Collection) > 0);
        long originalVersion;
        await using (var db = f.Database.CreateContext()) originalVersion = (await db.Documents.SingleAsync()).AccessVersion;
        var index = (IndexProxy)f.Host.Services.GetRequiredService<IDocumentIndex>();
        index.FailAfterRemove = true;
        using (var removal = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/index"))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, removal.StatusCode);
        Assert.Equal(0UL, await f.Vectors.CountAsync(f.Collection));
        await using (var db = f.Database.CreateContext())
        {
            Assert.True((await db.Documents.SingleAsync()).AccessVersion > originalVersion);
            Assert.Empty(await db.AuditEvents.Where(item => item.Action == "document.index_removed").ToArrayAsync());
        }
        index.FailAfterRemove = false;
        using (var blocked = await f.Refresh()) Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        await using (var db = f.Database.CreateContext())
            Assert.Single(await db.Database.SqlQueryRaw<Guid>("SELECT \"DocumentId\" AS \"Value\" FROM document_index_removals").ToArrayAsync());
        // A new scope represents recovery by a restarted worker with no request-local state.
        await using (var scope = f.Host.Services.CreateAsyncScope())
        {
            var recovery = scope.ServiceProvider.GetRequiredService<DocumentProcessingService>();
            Assert.True(await recovery.RecoverIndexRemovalAsync(default));
            Assert.False(await recovery.RecoverIndexRemovalAsync(default));
        }
        await using (var db = f.Database.CreateContext())
        {
            Assert.Empty(await db.Database.SqlQueryRaw<Guid>("SELECT \"DocumentId\" AS \"Value\" FROM document_index_removals").ToArrayAsync());
            Assert.Single(await db.AuditEvents.Where(item => item.Action == "document.index_removed").ToArrayAsync());
        }
        using (var refresh = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, refresh.StatusCode);
        await f.Process();
        Assert.True(await f.Vectors.CountAsync(f.Collection) > 0);
    }

    [PostgreSqlFact]
    public async Task RevokedPendingRemovalDoesNotBlockRecoveryOfAnotherDocument()
    {
        await using var f = await Fixture.Start();
        using (var first = await f.Refresh()) Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await f.Process();
        var index = (IndexProxy)f.Host.Services.GetRequiredService<IDocumentIndex>();
        index.FailRemove = true;
        using (var removal = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/index"))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, removal.StatusCode);
        var blockedId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var revokedActor = Guid.NewGuid();
        await using (var db = f.Database.CreateContext())
        {
            var existing = await db.Documents.AsNoTracking().SingleAsync();
            db.Documents.Add(new Document { Id = blockedId, OwnerId = f.Admin.Id, RelativePath = "revoked.txt", ContentHash = existing.ContentHash });
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO document_index_removals (\"DocumentId\", \"ActorId\", \"RequestId\") VALUES ({blockedId}, {revokedActor}, {"revoked-recovery"})");
        }
        index.FailRemove = false;
        await using (var scope = f.Host.Services.CreateAsyncScope())
        {
            var recovery = scope.ServiceProvider.GetRequiredService<DocumentProcessingService>();
            Assert.True(await recovery.RecoverIndexRemovalAsync(default));
            Assert.False(await recovery.RecoverIndexRemovalAsync(default));
        }
        await using (var db = f.Database.CreateContext())
            Assert.Equal(blockedId, Assert.Single(await db.Database.SqlQueryRaw<Guid>("SELECT \"DocumentId\" AS \"Value\" FROM document_index_removals").ToArrayAsync()));
    }

    [PostgreSqlFact]
    public async Task FailedIndexDeletionDoesNotReportSuccessAndCanBeRetried()
    {
        await using var f = await Fixture.Start(); using var queued = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await f.Process();
        long versionBeforeRemoval;
        await using (var db = f.Database.CreateContext()) versionBeforeRemoval = (await db.Documents.SingleAsync()).AccessVersion;
        var index = (IndexProxy)f.Host.Services.GetRequiredService<IDocumentIndex>(); index.FailRemove = true;
        using var failed = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/index"); Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        await using (var db = f.Database.CreateContext())
        {
            Assert.Single(await db.AuditEvents.Where(entry => entry.Action == "document.index_removal_requested").ToArrayAsync());
            Assert.Empty(await db.AuditEvents.Where(entry => entry.Action == "document.index_removed").ToArrayAsync());
            Assert.True((await db.Documents.SingleAsync()).AccessVersion > versionBeforeRemoval);
        }
        index.FailRemove = false; using var retry = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/index");
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode); Assert.Equal(0UL, await f.Vectors.CountAsync(f.Collection));
    }

    [PostgreSqlFact]
    public async Task DisableRemoveIndexAndEnableHaveDistinctEffectsWithoutDeletingSource()
    {
        await using var f = await Fixture.Start();
        var original = await File.ReadAllBytesAsync(f.Path);
        using var queued = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await f.Process();
        Assert.Equal(1UL, await f.Vectors.CountAsync(f.Collection));
        Guid owner; Guid id;
        await using (var db = f.Database.CreateContext())
        {
            var document = await db.Documents.SingleAsync(); owner = document.OwnerId; id = document.Id;
            Assert.NotNull(await new DocumentDownloadService(new EfDocumentCatalogStore(db), new DocumentFileReader(f.Options, settings: TestDocumentLimits.Settings)).DownloadAsync(owner, id, default));
        }
        using var disabled = await f.Host.SendAsync(HttpMethod.Put, f.Route + "/enabled", """{"isEnabled":false}""");
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        Assert.Equal(1UL, await f.Vectors.CountAsync(f.Collection)); // Disabling is logical; vectors need not be physically removed.
        await using (var db = f.Database.CreateContext())
        {
            var store = new EfDocumentCatalogStore(db);
            Assert.Empty(await store.ReadableAsync(owner, default));
            Assert.Null(await new DocumentDownloadService(store, new DocumentFileReader(f.Options, settings: TestDocumentLimits.Settings)).DownloadAsync(owner, id, default));
        }
        using var removed = await f.Host.SendAsync(HttpMethod.Delete, f.Route + "/index");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(0UL, await f.Vectors.CountAsync(f.Collection));
        Assert.Equal(original, await File.ReadAllBytesAsync(f.Path));
        await using (var db = f.Database.CreateContext())
        {
            Assert.False((await db.Documents.SingleAsync()).IsEnabled);
            Assert.Single(await db.DocumentFragments.ToArrayAsync());
            Assert.Single(await db.DocumentUserAccess.ToArrayAsync());
            Assert.Single(await db.DocumentKnowledgeSources.ToArrayAsync());
        }
        using var enabled = await f.Host.SendAsync(HttpMethod.Put, f.Route + "/enabled", """{"isEnabled":true}""");
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        Assert.Equal(0UL, await f.Vectors.CountAsync(f.Collection)); // Enabling alone does not run indexing.
        await using (var db = f.Database.CreateContext())
        {
            Assert.Equal(owner, (await db.Documents.SingleAsync()).OwnerId);
            Assert.NotNull(await new DocumentDownloadService(new EfDocumentCatalogStore(db), new DocumentFileReader(f.Options, settings: TestDocumentLimits.Settings)).DownloadAsync(owner, id, default));
            var document = await db.Documents.SingleAsync();
            var fragment = await db.DocumentFragments.SingleAsync();
            var source = new doc_reader.Application.Models.SourceDocument(document.RelativePath, fragment.Text, id, document.ContentHash,
                document.AccessVersion, Fragments: [new(fragment.Text, fragment.Ordinal, fragment.Id, fragment.Page, fragment.Section)],
                ExtractionKey: document.ExtractionKey, ModifiedAtUtc: document.ModifiedAtUtc);
            var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(f.Options with { Vector = new(f.Collection, 4) }), f.Model, new AllowedScope(), f.Vectors);
            await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.AnswerInConversationAsync("question", [], true, [source]));
            Assert.Equal(0UL, await f.Vectors.CountAsync(f.Collection));
        }
        using var reindex = await f.Refresh(); Assert.Equal(HttpStatusCode.Accepted, reindex.StatusCode);
        await f.Process();
        Assert.Equal(1UL, await f.Vectors.CountAsync(f.Collection));
        Assert.Equal(original, await File.ReadAllBytesAsync(f.Path));
        await using var check = f.Database.CreateContext();
        Assert.Single(await check.AuditEvents.Where(e => e.Action == "document.disabled").ToArrayAsync());
        Assert.Single(await check.AuditEvents.Where(e => e.Action == "document.enabled").ToArrayAsync());
        Assert.Single(await check.AuditEvents.Where(e => e.Action == "document.index_removed").ToArrayAsync());
    }

    private sealed class Fixture(Database database, Host host, AppUser admin, KnowledgeSource source, Guid documentId, QdrantClient vectors, string collection, ModelHandler model) : IAsyncDisposable
    {
        internal Database Database => database; internal Host Host => host; internal AppUser Admin => admin;
        internal KnowledgeSource Source => source; internal QdrantClient Vectors => vectors; internal string Collection => collection; internal ModelHandler Model => model;
        internal BackendOptions Options => host.Services.GetRequiredService<BackendOptions>();
        internal string Path => System.IO.Path.Combine(Options.Storage.DocumentRoot, "input.txt");
        internal string Route => "/api/admin/documents/" + documentId;
        internal static async Task<Fixture> Start(bool spreadsheet = false)
        {
            var database = await Database.CreateAsync();
            var vectors = new QdrantClient("127.0.0.1", int.Parse(Environment.GetEnvironmentVariable("GEO_AI_TEST_QDRANT_GRPC_PORT")!));
            var collection = "processing_" + Guid.NewGuid().ToString("N"); var model = new ModelHandler();
            try
            {
                var admin = new AppUser { Username = "admin", NormalizedUsername = "ADMIN", Role = "admin" };
                admin.PasswordHash = new UserPasswordHasher().Hash(admin, "processing-test-password");
                var reader = new AppUser { Username = "reader", NormalizedUsername = "READER", Role = "user" };
                var source = new KnowledgeSource { Name = "source", UpdatedByUserId = admin.Id };
                await using (var db = database.CreateContext()) { await db.Database.MigrateAsync(); db.AddRange(admin, reader, source); db.KnowledgeSourceUserAccess.Add(new() { KnowledgeSourceId = source.Id, UserId = admin.Id }); await db.SaveChangesAsync(); }
                var host = await Host.StartAsync(configureServices: services =>
                {
                    services.AddScoped(_ => database.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
                    services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>(); services.AddScoped<IProcessingJobStore, EfProcessingJobStore>();
                    services.AddScoped<IDocumentProcessingStore, EfDocumentProcessingStore>();
                    if (spreadsheet) services.AddSingleton<IDocumentTextExtractor>(new DocumentTextExtractor(DocumentExtractionIntegrationTests.ArchiveLimits, spreadsheets: [
                        new CsvSpreadsheetExtractor(new CsvExtractionOptions { MaxBytes = 1000000, MaxRows = 1000,
                            MaxColumns = 100, MaxCells = 10000, Delimiter = ';' }),
                        new XlsxSpreadsheetExtractor(new XlsxExtractionOptions { MaxBytes = 1000000, MaxUncompressedBytes = 10000000,
                            MaxArchiveEntries = 100, MaxSheets = 20, MaxRows = 1000, MaxColumns = 100, MaxCells = 10000 })]));
                    services.AddSingleton<IDocumentIndex>(provider => new IndexProxy(new RagPipeline(TestInferenceLimits.WithIndexing(provider.GetRequiredService<BackendOptions>() with { Vector = new(collection, 4) }), model, vectors)));
                });
                await File.WriteAllTextAsync(System.IO.Path.Combine(host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot, "input.txt"), "ORIGINAL");
                Guid id;
                await using (var db = database.CreateContext()) id = (await new DocumentCatalogService(new EfDocumentCatalogStore(db), new DocumentContentReader(host.Services.GetRequiredService<BackendOptions>(), settings: TestDocumentLimits.Settings))
                    .RegisterAsync(admin.Id, reader.Id, "input.txt", [reader.Id], [], "processing-seed", default, [source.Id])).Id;
                using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"admin","password":"processing-test-password"}"""); Assert.Equal(HttpStatusCode.OK, login.StatusCode);
                return new(database, host, admin, source, id, vectors, collection, model);
            }
            catch { vectors.Dispose(); await database.DisposeAsync(); throw; }
        }
        internal Task<HttpResponseMessage> Refresh() => host.SendAsync(HttpMethod.Post, Route + "/refresh");
        internal async Task Process() { await using var scope = host.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<DocumentProcessingService>().ProcessNextAsync(default); }
        public async ValueTask DisposeAsync() { if (await vectors.CollectionExistsAsync(collection)) await vectors.DeleteCollectionAsync(collection); vectors.Dispose(); await host.DisposeAsync(); await database.DisposeAsync(); }
    }
    private sealed class ModelHandler : HttpMessageHandler
    {
        internal bool Fail; internal Func<Task>? Before;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Before is not null) await Before();
            if (Fail) return new(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("PRIVATE_INFERENCE_ERROR") };
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { embeddings = Enumerable.Range(0, body.RootElement.GetProperty("input").GetArrayLength()).Select(_ => new[] { 1f, 0f, 0f, 0f }).ToArray() }) };
        }
    }
    private sealed class AllowedScope : IDocumentScopeValidator
    {
        public Task ValidateAsync(IReadOnlyList<doc_reader.Application.Models.SourceDocument> documents, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class IndexProxy(IDocumentIndex index) : IDocumentIndex
    {
        internal bool FailRemove;
        internal bool FailAfterRemove;
        internal Func<Task>? BeforeRemove;
        public Task<int> IndexAsync(doc_reader.Application.Models.SourceDocument document, Func<CancellationToken, Task> validate, CancellationToken token) => index.IndexAsync(document, validate, token);
        public async Task RemoveAsync(Guid id, Func<CancellationToken, Task> validate, CancellationToken token)
        {
            if (BeforeRemove is not null) await BeforeRemove();
            if (FailRemove) throw new doc_reader.Application.Exceptions.DocumentIndexException(ProcessingFailure.IndexUnavailable);
            await index.RemoveAsync(id, validate, token);
            if (FailAfterRemove) throw new doc_reader.Application.Exceptions.DocumentIndexException(ProcessingFailure.IndexUnavailable);
        }
    }
}
