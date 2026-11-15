using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Qdrant.Client;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresProcessingJobTests
{
    private const string Previous = "20261028113313_DocumentMetadataFragmentsAndSources";

    [PostgreSqlFact]
    public async Task ExpiredIndexingNeverAutomaticallyRetriesWhileLateQdrantWriteCanStillFinish()
    {
        var port = int.Parse(Environment.GetEnvironmentVariable("GEO_AI_TEST_QDRANT_GRPC_PORT")
            ?? throw new InvalidOperationException("Run the isolated database and Qdrant smoke script."));
        using var vectors = new QdrantClient("127.0.0.1", port);
        var collection = "late_claim_" + Guid.NewGuid().ToString("N");
        await vectors.CreateCollectionAsync(collection, new Qdrant.Client.Grpc.VectorParams
        { Size = 4, Distance = Qdrant.Client.Grpc.Distance.Cosine });
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? remoteWrite = null;
        try
        {
            await using var fixture = await Fixture.CreateAsync();
            await fixture.EnqueueAsync();
            var options = DocumentExtractionIntegrationTests.Options(Path.GetTempPath()) with
            {
                DocumentJobAutoRetryLimit = 1,
                InferenceRequests = DocumentExtractionIntegrationTests.Options(Path.GetTempPath()).InferenceRequests with
                { RequestTimeout = TimeSpan.FromSeconds(5) }
            };
            ProcessingJobClaim claim;
            await using (var db = fixture.Database.CreateContext())
            {
                var jobs = new EfProcessingJobStore(db, options: options);
                claim = (await jobs.ClaimNextAsync(default))!;
                var processing = new EfDocumentProcessingStore(db, new EfDocumentCatalogStore(db), jobs, options: options);
                await processing.SetStageAsync(claim, ProcessingJobStage.Indexing, default);
                await processing.ValidateWorkAsync(claim, default);
            }

            // Simulate a delayed external operation after backend validation;
            // the network call itself begins only after release. This does not
            // prove how Qdrant handles a request already accepted over the wire.
            remoteWrite = WriteAfterReleaseAsync();
            async Task WriteAfterReleaseAsync()
            {
                await release.Task;
                await vectors.UpsertAsync(collection, [new Qdrant.Client.Grpc.PointStruct
                {
                    Id = new Qdrant.Client.Grpc.PointId { Uuid = Guid.NewGuid().ToString() },
                    Vectors = new float[] { 1, 0, 0, 0 }
                }], wait: true);
            }

            var remaining = claim.DeadlineAtUtc!.Value - DateTime.UtcNow;
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining + TimeSpan.FromMilliseconds(100));
            await using (var db = fixture.Database.CreateContext())
            {
                var jobs = new EfProcessingJobStore(db, options: options);
                var processing = new EfDocumentProcessingStore(db, new EfDocumentCatalogStore(db), jobs, options: options);
                await processing.RecoverExpiredAsync(DateTime.UtcNow, default);
                var attempt = Assert.Single(await db.ProcessingJobs.AsNoTracking().ToArrayAsync());
                Assert.Equal(ProcessingJobState.Failed, attempt.Status);
                Assert.Null(await jobs.ClaimNextAsync(default));
                await Assert.ThrowsAsync<DocumentFileChangedException>(() => processing.ValidateWorkAsync(claim, default));
            }

            release.TrySetResult();
            await remoteWrite;
            Assert.Equal(1UL, await vectors.CountAsync(collection)); // The simulated delayed external operation still writes after expiry.
            await using var check = fixture.Database.CreateContext();
            var completed = await new EfProcessingJobStore(check, options: options).CompleteAsync(
                claim, null, [], 1, claim.ContentHash, claim.ExtractionKey, default);
            Assert.Equal(ProcessingJobState.Failed, completed.Status);
            Assert.Single(await check.ProcessingJobs.AsNoTracking().ToArrayAsync());
        }
        finally
        {
            release.TrySetResult();
            if (remoteWrite is not null) await remoteWrite;
            if (await vectors.CollectionExistsAsync(collection)) await vectors.DeleteCollectionAsync(collection);
        }
    }

    [PostgreSqlFact] public Task InterruptedDuringExtractionCanBeRequeued() => CheckInterruptedAttemptAsync(ProcessingJobStage.Extracting, true);
    [PostgreSqlFact] public Task InterruptedDuringChunkingCanBeRequeued() => CheckInterruptedAttemptAsync(ProcessingJobStage.Chunking, true);
    [PostgreSqlFact] public Task InterruptedDuringIndexingCannotBeRequeued() => CheckInterruptedAttemptAsync(ProcessingJobStage.Indexing, false);

    private static async Task CheckInterruptedAttemptAsync(ProcessingJobStage stage, bool shouldRetry)
    {
        await using var fixture = await Fixture.CreateAsync();
        var original = await fixture.EnqueueAsync();
        var claim = (await fixture.ClaimAsync())!;
        var options = DocumentExtractionIntegrationTests.Options(Path.GetTempPath()) with { DocumentJobAutoRetryLimit = 1 };
        await using (var db = fixture.Database.CreateContext())
        {
            var jobs = new EfProcessingJobStore(db, options: options);
            var documents = new EfDocumentProcessingStore(db, new EfDocumentCatalogStore(db), jobs, options: options);
            await documents.SetStageAsync(claim, stage, default);
            await jobs.CompleteInterruptedAsync(claim, ProcessingInterruption.WorkerStopping, claim.ContentHash, claim.ExtractionKey, default);
        }
        await using (var db = fixture.Database.CreateContext())
        {
            var attempts = await db.ProcessingJobs.OrderBy(job => job.Attempt).ToArrayAsync();
            Assert.Equal(shouldRetry ? 2 : 1, attempts.Length);
            Assert.Equal(ProcessingJobState.Failed, attempts[0].Status);
            var audit = await db.AuditEvents.SingleAsync(item => item.EntityId == original.Id.ToString() && item.Action == "processing_job.failed");
            using var changes = System.Text.Json.JsonDocument.Parse(audit.Changes);
            Assert.Equal(stage.ToString(), changes.RootElement.GetProperty("InterruptedStage").GetString());
            if (shouldRetry)
            {
                Assert.Equal(ProcessingJobState.Queued, attempts[1].Status);
                Assert.Equal(original.Id, attempts[1].PreviousJobId);
                Assert.Equal(2, attempts[1].Attempt);
            }
            var docs = new EfDocumentProcessingStore(db, new EfDocumentCatalogStore(db), new EfProcessingJobStore(db), options: options);
            await Assert.ThrowsAsync<DocumentFileChangedException>(() => docs.ValidateWorkAsync(claim, default));
        }
    }

    [PostgreSqlFact]
    public async Task InterruptedAttemptDoesNotRequeueAfterManagerRevocation()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.EnqueueAsync();
        var claim = (await fixture.ClaimAsync())!;
        var options = DocumentExtractionIntegrationTests.Options(Path.GetTempPath()) with { DocumentJobAutoRetryLimit = 1 };
        await using (var db = fixture.Database.CreateContext())
        {
            await db.GroupMemberships.Where(member => member.GroupId == fixture.Group.Id && member.UserId == fixture.Manager.Id).ExecuteDeleteAsync();
            var jobs = new EfProcessingJobStore(db, options: options);
            await jobs.CompleteInterruptedAsync(claim, ProcessingInterruption.WorkerStopping, claim.ContentHash, claim.ExtractionKey, default);
        }
        await using var check = fixture.Database.CreateContext();
        var attempt = Assert.Single(await check.ProcessingJobs.ToArrayAsync());
        Assert.Equal(ProcessingFailure.AccessRevoked, attempt.Failure);
    }

    [PostgreSqlFact]
    public async Task AutomaticRetryIsBoundedAndEachAttemptGetsANewFencingToken()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.EnqueueAsync();
        var options = DocumentExtractionIntegrationTests.Options(Path.GetTempPath()) with { DocumentJobAutoRetryLimit = 1 };
        ProcessingJobClaim first;
        await using (var db = fixture.Database.CreateContext())
        {
            var jobs = new EfProcessingJobStore(db, options: options);
            first = (await jobs.ClaimNextAsync(default))!;
            await jobs.CompleteInterruptedAsync(first, ProcessingInterruption.WorkerStopping, first.ContentHash, first.ExtractionKey, default);
        }
        await using (var db = fixture.Database.CreateContext())
        {
            var jobs = new EfProcessingJobStore(db, options: options);
            var second = (await jobs.ClaimNextAsync(default))!;
            Assert.NotEqual(first.JobId, second.JobId);
            Assert.NotEqual(first.Token, second.Token);
            await jobs.CompleteInterruptedAsync(second, ProcessingInterruption.WorkerStopping, second.ContentHash, second.ExtractionKey, default);
        }
        await using var check = fixture.Database.CreateContext();
        var attempts = await check.ProcessingJobs.OrderBy(job => job.Attempt).ToArrayAsync();
        Assert.Equal(2, attempts.Length);
        Assert.All(attempts, attempt => Assert.Equal(ProcessingJobState.Failed, attempt.Status));
        Assert.Single(await check.AuditEvents.Where(item => item.Action == "processing_job.auto_retry_queued").ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task ExpiredClaimCannotAdvanceOrSucceedBeforeRecoverySweep()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.EnqueueAsync();
        var options = DocumentExtractionIntegrationTests.Options(Path.GetTempPath());
        options = options with { InferenceRequests = options.InferenceRequests with { RequestTimeout = TimeSpan.FromMilliseconds(100) } };
        ProcessingJobClaim claim;
        await using (var db = fixture.Database.CreateContext())
            claim = (await new EfProcessingJobStore(db, options: options).ClaimNextAsync(default))!;
        await Task.Delay(250);
        await using (var db = fixture.Database.CreateContext())
        {
            var store = new EfDocumentProcessingStore(db, new EfDocumentCatalogStore(db), new EfProcessingJobStore(db));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SetStageAsync(claim, ProcessingJobStage.Indexing, default));
        }
        var completed = await fixture.CompleteAsync(claim, null);
        Assert.Equal(ProcessingJobState.Failed, completed.Status);
        Assert.Equal(ProcessingFailure.ProcessingFailed, completed.Failure);
        Assert.Null(completed.Stage);
    }

    [PostgreSqlFact]
    public async Task StageUpdatesRequireCurrentClaimAndAccess()
    {
        await using var fixture = await Fixture.CreateAsync();
        var job = await fixture.EnqueueAsync();
        var claim = (await fixture.ClaimAsync())!;
        await using (var db = fixture.Database.CreateContext())
        {
            var store = new EfDocumentProcessingStore(db, new EfDocumentCatalogStore(db), new EfProcessingJobStore(db));
            await Assert.ThrowsAsync<DocumentFileChangedException>(() => store.SetStageAsync(claim with { Token = Guid.NewGuid() }, ProcessingJobStage.Extracting, default));
            await store.SetStageAsync(claim, ProcessingJobStage.Extracting, default);
            await store.SetStageAsync(claim, ProcessingJobStage.Indexing, default);
        }
        await using (var db = fixture.Database.CreateContext())
        {
            Assert.Equal(ProcessingJobStage.Indexing, (await db.ProcessingJobs.SingleAsync(row => row.Id == job.Id)).Stage);
            await db.GroupMemberships.Where(member => member.GroupId == fixture.Group.Id && member.UserId == fixture.Manager.Id).ExecuteDeleteAsync();
        }
        await using (var db = fixture.Database.CreateContext())
        {
            var store = new EfDocumentProcessingStore(db, new EfDocumentCatalogStore(db), new EfProcessingJobStore(db));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => store.SetStageAsync(claim, ProcessingJobStage.Extracting, default));
        }
        Assert.Equal(ProcessingFailure.AccessRevoked, (await fixture.CompleteAsync(claim, null)).Failure);
        await using var check = fixture.Database.CreateContext();
        Assert.Null((await check.ProcessingJobs.SingleAsync(row => row.Id == job.Id)).Stage);
    }

    [PostgreSqlFact]
    public async Task StagePersistsOnlyWhileProcessingAndClearsOnCompletion()
    {
        await using var fixture = await Fixture.CreateAsync();
        var queued = await fixture.EnqueueAsync();
        await using (var read = fixture.Database.CreateContext())
            Assert.Null((await read.ProcessingJobs.SingleAsync(job => job.Id == queued.Id)).Stage);

        var claim = (await fixture.ClaimAsync())!;
        await using (var edit = fixture.Database.CreateContext())
        {
            var job = await edit.ProcessingJobs.SingleAsync(row => row.Id == queued.Id);
            job.SetStage(ProcessingJobStage.Extracting);
            await edit.SaveChangesAsync();
        }
        await using (var read = fixture.Database.CreateContext())
            Assert.Equal(ProcessingJobStage.Extracting, (await read.ProcessingJobs.SingleAsync(job => job.Id == queued.Id)).Stage);

        var completed = await fixture.CompleteAsync(claim, ProcessingFailure.IndexUnavailable);
        Assert.Null(completed.Stage);
        await fixture.Database.AssertDatabaseErrorAsync(database => database.ProcessingJobs.Where(job => job.Id == queued.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(job => job.Stage, ProcessingJobStage.Indexing)), PostgresErrorCodes.CheckViolation);
    }

    [PostgreSqlFact]
    public async Task FailureRetryAndIdempotentCompletionPreserveAttemptsAndSafeResults()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.EnqueueAsync();
        Assert.Equal(ProcessingJobState.Queued, first.Status); Assert.Equal(1, first.Attempt);
        var claim = await fixture.ClaimAsync(); Assert.NotNull(claim);
        await Assert.ThrowsAsync<ProcessingJobConflictException>(() => fixture.CompleteAsync(claim with { Token = Guid.NewGuid() }, null));
        var failed = await fixture.CompleteAsync(claim, ProcessingFailure.IndexUnavailable);
        Assert.Equal(ProcessingJobState.Failed, failed.Status);
        var retry = await fixture.EnqueueAsync(first.Id);
        Assert.NotEqual(first.Id, retry.Id); Assert.Equal(2, retry.Attempt); Assert.Equal(first.Id, retry.PreviousJobId);
        await Assert.ThrowsAsync<ProcessingJobConflictException>(() => fixture.EnqueueAsync(first.Id));
        var next = await fixture.ClaimAsync(); Assert.NotNull(next);
        var success = await fixture.CompleteAsync(next, null, [ProcessingWarning.MissingLocationMetadata]);
        Assert.Equal(ProcessingJobState.SucceededWithWarnings, success.Status);
        Assert.Null(success.Failure); Assert.Equal(1, success.IndexedFragments);
        Assert.Equal(new[] { "MissingLocationMetadata" }, success.Warnings);
        Assert.NotNull(success.StartedAtUtc); Assert.NotNull(success.FinishedAtUtc);
        // An identical claim cannot overwrite its first terminal result or append a duplicate completion event.
        var replay = await fixture.CompleteAsync(next, ProcessingFailure.ProcessingFailed);
        Assert.Equal(ProcessingJobState.SucceededWithWarnings, replay.Status);
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(2, await check.ProcessingJobs.CountAsync());
        Assert.Equal(6, await check.AuditEvents.CountAsync(entry => entry.EntityType == "processing_job"));
        var audit = string.Join("", await check.AuditEvents.Select(entry => entry.Changes).ToArrayAsync());
        Assert.DoesNotContain(next.Token.ToString(), audit);
        Assert.DoesNotContain("PRIVATE_FRAGMENT", audit);
        await fixture.Database.AssertDatabaseErrorAsync(database => database.ProcessingJobs.Where(job => job.Id == success.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(job => job.Status, ProcessingJobState.Queued)), PostgresErrorCodes.CheckViolation);
        await fixture.Database.AssertDatabaseErrorAsync(database => database.ProcessingJobs.Where(job => job.Id == first.Id).ExecuteDeleteAsync(), PostgresErrorCodes.CheckViolation);
    }

    [PostgreSqlFact]
    public async Task ConcurrentClaimsAndRetriesNeverDuplicateActiveWork()
    {
        await using var fixture = await Fixture.CreateAsync();
        var job = await fixture.EnqueueAsync();
        var claims = await Task.WhenAll(fixture.ClaimAsync(), fixture.ClaimAsync());
        var claim = Assert.Single(claims, value => value is not null)!;
        await fixture.CompleteAsync(claim, ProcessingFailure.ProcessingFailed);
        var errors = await Task.WhenAll(
            Record.ExceptionAsync(() => fixture.EnqueueAsync(job.Id)), Record.ExceptionAsync(() => fixture.EnqueueAsync(job.Id)));
        Assert.Single(errors, error => error is null);
        Assert.IsType<ProcessingJobConflictException>(Assert.Single(errors, error => error is not null));
        await using var check = fixture.Database.CreateContext();
        Assert.Equal(new[] { 1, 2 }, await check.ProcessingJobs.OrderBy(row => row.Attempt).Select(row => row.Attempt).ToArrayAsync());
        Assert.Equal(1, await check.ProcessingJobs.CountAsync(row => row.Status == ProcessingJobState.Queued));
    }

    [PostgreSqlFact]
    public async Task RevocationAndSnapshotChangesFailClosedBeforeClaimAndBeforeCompletion()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using (var database = fixture.Database.CreateContext())
        {
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new ProcessingJobService(new EfProcessingJobStore(database))
                .EnqueueAsync(fixture.Admin.Id, fixture.DocumentId, fixture.SourceId, null, "unassigned-root", default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfDocumentCatalogStore(database).ReadFragmentsAsync(fixture.Manager.Id, fixture.DocumentId, default));
        }
        var first = await fixture.EnqueueAsync();
        await using (var edit = fixture.Database.CreateContext())
            await edit.GroupMemberships.Where(member => member.UserId == fixture.Manager.Id).ExecuteDeleteAsync();
        Assert.Null(await fixture.ClaimAsync());
        await using (var edit = fixture.Database.CreateContext())
        {
            Assert.Equal(ProcessingFailure.AccessRevoked, (await edit.ProcessingJobs.SingleAsync()).Failure);
            edit.GroupMemberships.Add(new GroupMembership { UserId = fixture.Manager.Id, GroupId = fixture.Group.Id });
            await edit.SaveChangesAsync();
        }
        await fixture.EnqueueAsync(first.Id);
        var claim = await fixture.ClaimAsync(); Assert.NotNull(claim);
        await using (var worker = fixture.Database.CreateContext())
        {
            var changed = await new ProcessingJobService(new EfProcessingJobStore(worker)).CompleteAsync(claim, null, [], 1, new string('c', 64), claim.ExtractionKey, default);
            Assert.Equal(ProcessingFailure.DocumentChanged, changed.Failure);
        }
        await fixture.EnqueueAsync();
        claim = await fixture.ClaimAsync(); Assert.NotNull(claim);
        await using (var edit = fixture.Database.CreateContext())
            await edit.Documents.Where(document => document.Id == fixture.DocumentId).ExecuteUpdateAsync(setters => setters.SetProperty(document => document.AccessVersion, document => document.AccessVersion + 1));
        Assert.Equal(ProcessingFailure.DocumentChanged, (await fixture.CompleteAsync(claim, null)).Failure);
        var third = await fixture.EnqueueAsync();
        var lastClaim = await fixture.ClaimAsync(); Assert.NotNull(lastClaim);
        await using (var edit = fixture.Database.CreateContext())
            await edit.KnowledgeSources.Where(source => source.Id == fixture.SourceId).ExecuteUpdateAsync(setters => setters.SetProperty(source => source.IsEnabled, false));
        Assert.Equal(ProcessingFailure.AccessRevoked, (await fixture.CompleteAsync(lastClaim, null)).Failure);
        Assert.Equal(4, third.Attempt);
    }

    [PostgreSqlFact]
    public async Task AuditAssignmentsAreScopedRevocableAndTheirChangesRollbackAtomically()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var database = fixture.Database.CreateContext();
        var store = new EfAuditStore(database);
        Assert.Empty(await store.ReadAssignedAsync(fixture.Admin.Id, 0, 10, default));
        Assert.Empty(await store.ReadAssignedAsync(fixture.Auditor.Id, 0, 10, default));
        await store.ReplaceAccessAsync(fixture.Admin.Id, fixture.EventId, [fixture.Admin.Id, fixture.Owner.Id], [fixture.AuditGroup.Id], "audit-grant", default);
        Assert.Equal(fixture.EventId, Assert.Single(await store.ReadAssignedAsync(fixture.Auditor.Id, 0, 1, default)).Id);
        Assert.Single(await store.ReadAssignedAsync(fixture.Admin.Id, 0, 10, default));
        Assert.Empty(await store.ReadAssignedAsync(fixture.Owner.Id, 0, 10, default)); // Assigned user without audit capability.
        Assert.Empty(await store.ReadAssignedAsync(fixture.Auditor.Id, 1, 10, default));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => store.ReplaceAccessAsync(fixture.Auditor.Id, fixture.EventId, [fixture.Auditor.Id], [], "denied", default));
        await using (var invalid = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<DbUpdateException>(() => new EfAuditStore(invalid).ReplaceAccessAsync(fixture.Admin.Id, fixture.EventId, [Guid.NewGuid()], [], "bad-grant", default));
        Assert.Single(await store.ReadAssignedAsync(fixture.Auditor.Id, 0, 10, default));
        Assert.False(await database.AuditEvents.AnyAsync(entry => entry.RequestId == "bad-grant"));
        await database.GroupMemberships.Where(member => member.UserId == fixture.Auditor.Id).ExecuteDeleteAsync();
        Assert.Empty(await store.ReadAssignedAsync(fixture.Auditor.Id, 0, 10, default));
        await store.ReplaceAccessAsync(fixture.Admin.Id, fixture.EventId, [fixture.Auditor.Id], [], "audit-direct", default);
        Assert.Single(await store.ReadAssignedAsync(fixture.Auditor.Id, 0, 10, default));
        await database.Users.Where(user => user.Id == fixture.Auditor.Id).ExecuteUpdateAsync(setters => setters.SetProperty(user => user.Role, "user"));
        Assert.Empty(await store.ReadAssignedAsync(fixture.Auditor.Id, 0, 10, default));
        await fixture.Database.AssertDatabaseErrorAsync(context => context.AuditEvents.Where(entry => entry.Id == fixture.EventId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(entry => entry.Action, "tampered")), PostgresErrorCodes.CheckViolation);
        await fixture.Database.AssertDatabaseErrorAsync(context => context.AuditEvents.Where(entry => entry.Id == fixture.EventId).ExecuteDeleteAsync(), PostgresErrorCodes.CheckViolation);
    }

    [PostgreSqlFact]
    public async Task UpgradeRepeatedMigrationAndProtectedRollbackKeepExistingDomainData()
    {
        await using var fixture = await Fixture.CreateAsync(Previous);
        await using (var database = fixture.Database.CreateContext())
        {
            await database.Database.MigrateAsync();
            await database.GetService<IMigrator>().MigrateAsync(Previous); // No new job/scope history yet.
            await database.Database.MigrateAsync();
            Assert.Equal("PRIVATE_FRAGMENT", (await database.DocumentFragments.SingleAsync()).Text);
            Assert.Equal(fixture.SourceId, (await database.DocumentKnowledgeSources.SingleAsync()).KnowledgeSourceId);
            Assert.Equal(fixture.EventId, (await database.AuditEvents.SingleAsync()).Id);
        }
        var job = await fixture.EnqueueAsync();
        await using var check = fixture.Database.CreateContext();
        await check.Database.MigrateAsync();
        var error = await Assert.ThrowsAsync<PostgresException>(() => check.GetService<IMigrator>().MigrateAsync(Previous));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(9, (await check.Database.GetAppliedMigrationsAsync()).Count());
        await check.Database.MigrateAsync(); // Restore the current model before querying its newly added columns.
        Assert.Equal(job.Id, (await check.ProcessingJobs.SingleAsync()).Id);
        // FK SET NULL is permitted without erasing the historical request or audit event.
        await check.Users.Where(user => user.Id == fixture.Manager.Id).ExecuteDeleteAsync();
        Assert.Null((await check.ProcessingJobs.AsNoTracking().SingleAsync()).RequestedByUserId);
        Assert.Null((await check.AuditEvents.AsNoTracking().SingleAsync(entry => entry.EntityType == "processing_job")).ActorUserId);
        Assert.Contains(fixture.Manager.Id.ToString(), (await check.AuditEvents.AsNoTracking().SingleAsync(entry => entry.EntityType == "processing_job")).Changes!);
        Assert.Null(await fixture.ClaimAsync());
    }

    [PostgreSqlFact]
    public async Task InvalidPersistenceResultsAndAuditFailuresRollbackTheWholeTransition()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using (var invalid = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<DbUpdateException>(() => new EfProcessingJobStore(invalid).EnqueueAsync(fixture.Manager.Id, fixture.DocumentId, fixture.SourceId, null, new string('x', 65), default));
        await using (var check = fixture.Database.CreateContext())
        {
            Assert.Empty(await check.ProcessingJobs.ToArrayAsync());
            Assert.Single(await check.AuditEvents.ToArrayAsync());
        }
        var queued = await fixture.EnqueueAsync();
        var claim = await fixture.ClaimAsync(); Assert.NotNull(claim);
        await using (var invalid = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<DbUpdateException>(() => new EfProcessingJobStore(invalid)
                .CompleteAsync(claim, null, [(ProcessingWarning)99], 1, claim.ContentHash, claim.ExtractionKey, default));
        await using (var check = fixture.Database.CreateContext())
        {
            Assert.Equal(ProcessingJobState.Processing, (await check.ProcessingJobs.SingleAsync()).Status);
            Assert.Equal(2, await check.AuditEvents.CountAsync(entry => entry.EntityType == "processing_job"));
        }
        Assert.Equal(ProcessingJobState.Succeeded, (await fixture.CompleteAsync(claim, null)).Status);
        Assert.Equal(1, queued.Attempt);
    }

    private sealed class Fixture(Database database) : IAsyncDisposable
    {
        public Database Database { get; } = database;
        public AppUser Admin { get; } = User("admin", "admin");
        public AppUser Owner { get; } = User("owner", "user");
        public AppUser Manager { get; } = User("manager", "knowledge_admin");
        public AppUser Auditor { get; } = User("auditor", "auditor");
        public AppGroup Group { get; } = new() { Name = "Source managers" };
        public AppGroup AuditGroup { get; } = new() { Name = "Audit readers" };
        public Guid SourceId { get; } = Guid.NewGuid();
        public Guid DocumentId { get; } = Guid.NewGuid();
        public Guid EventId { get; } = Guid.NewGuid();

        public static async Task<Fixture> CreateAsync(string? migration = null)
        {
            var fixture = new Fixture(await Database.CreateAsync());
            try
            {
                await using var context = fixture.Database.CreateContext();
                if (migration is null) await context.Database.MigrateAsync(); else await context.GetService<IMigrator>().MigrateAsync(migration);
                context.Users.AddRange(fixture.Admin, fixture.Owner, fixture.Manager, fixture.Auditor);
                context.Groups.AddRange(fixture.Group, fixture.AuditGroup);
                context.GroupMemberships.AddRange(new GroupMembership { GroupId = fixture.Group.Id, UserId = fixture.Manager.Id }, new GroupMembership { GroupId = fixture.AuditGroup.Id, UserId = fixture.Auditor.Id });
                context.KnowledgeSources.Add(new KnowledgeSource
                {
                    Id = fixture.SourceId,
                    Name = "Source",
                    UpdatedByUserId = fixture.Admin.Id,
                    Groups = [new KnowledgeSourceGroupAccess { GroupId = fixture.Group.Id }]
                });
                var hash = new string('a', 64); var key = new string('b', 64);
                var document = new Document
                {
                    Id = fixture.DocumentId,
                    OwnerId = fixture.Owner.Id,
                    RelativePath = "synthetic.txt",
                    FileName = "synthetic.txt",
                    MediaType = "text/plain",
                    SizeBytes = 16,
                    ModifiedAtUtc = DateTime.UtcNow,
                    ContentHash = hash,
                    ExtractionKey = key,
                    KnowledgeSources = [new DocumentKnowledgeSource { KnowledgeSourceId = fixture.SourceId }],
                    Fragments = [new DocumentFragment { Id = Guid.NewGuid(), Ordinal = 0, Text = "PRIVATE_FRAGMENT", ContentHash = hash, ExtractionKey = key }]
                };
                context.AuditEvents.Add(new AuditEvent { Id = fixture.EventId, ActorUserId = fixture.Admin.Id, Action = "test.setup", EntityType = "document", EntityId = fixture.DocumentId.ToString(), Changes = "{}" });
                if (migration is null) context.Documents.Add(document);
                await context.SaveChangesAsync();
                if (migration is not null) await LegacyDocuments.InsertAsync(context, document);
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }
        public async Task<ProcessingJob> EnqueueAsync(Guid? retryId = null)
        { await using var context = Database.CreateContext(); return await new ProcessingJobService(new EfProcessingJobStore(context)).EnqueueAsync(Manager.Id, DocumentId, SourceId, retryId, "enqueue-test", default); }
        public async Task<ProcessingJobClaim?> ClaimAsync()
        { await using var context = Database.CreateContext(); return await new EfProcessingJobStore(context).ClaimNextAsync(default); }
        public async Task<ProcessingJob> CompleteAsync(ProcessingJobClaim claim, ProcessingFailure? failure, ProcessingWarning[]? warnings = null)
        { await using var context = Database.CreateContext(); return await new ProcessingJobService(new EfProcessingJobStore(context)).CompleteAsync(claim, failure, warnings ?? [], failure.HasValue ? null : 1, claim.ContentHash, claim.ExtractionKey, default); }
        private static AppUser User(string name, string role) => new() { Username = name, NormalizedUsername = name.ToUpperInvariant(), PasswordHash = "TEST_ONLY", Role = role };
        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}
