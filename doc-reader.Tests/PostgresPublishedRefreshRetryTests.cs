using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresPublishedRefreshRetryTests
{
    [PostgreSqlFact] public Task PublishedRefreshBeforeIndexingCanBeRetried() => CheckAsync(false);
    [PostgreSqlFact] public Task PublishedRefreshDuringIndexingIsNotRetried() => CheckAsync(true);

    private static async Task CheckAsync(bool indexing)
    {
        await using var isolated = await Database.CreateAsync();
        var actor = new AppUser { Username = "retry-manager", NormalizedUsername = "RETRY-MANAGER", PasswordHash = "TEST_ONLY", Role = "knowledge_admin" };
        var owner = new AppUser { Username = "retry-owner", NormalizedUsername = "RETRY-OWNER", PasswordHash = "TEST_ONLY", Role = "user" };
        var source = new KnowledgeSource { Name = "retry-source", UpdatedByUserId = actor.Id, Users = [new KnowledgeSourceUserAccess { UserId = actor.Id }] };
        var oldHash = new string('a', 64); var oldKey = new string('b', 64);
        var newHash = new string('c', 64); var newKey = new string('d', 64);
        var snapshot = new DocumentContentSnapshot("new content", newHash, "retry.txt", "text/plain", 11, DateTime.UtcNow,
            newKey, [new DocumentFragmentSnapshot("new content")]);
        var document = new Document { OwnerId = owner.Id, RelativePath = "retry.txt", ContentHash = oldHash, ExtractionKey = oldKey,
            KnowledgeSources = [new DocumentKnowledgeSource { KnowledgeSourceId = source.Id }] };
        var options = DocumentExtractionIntegrationTests.Options(Path.GetTempPath()) with { DocumentJobAutoRetryLimit = 1 };
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync(); db.Users.AddRange(actor, owner); db.KnowledgeSources.Add(source); db.Documents.Add(document);
            await db.SaveChangesAsync();
        }
        ProcessingJobClaim claim;
        await using (var db = isolated.CreateContext())
        {
            var jobs = new EfProcessingJobStore(db, options: options);
            var queued = await jobs.EnqueueRefreshAsync(actor.Id, document.Id, source.Id, "fixture-refresh", default);
            db.ProcessingJobRefreshes.Add(new ProcessingJobRefresh { JobId = queued.Id, InputContentHash = newHash });
            await db.SaveChangesAsync();
            claim = (await jobs.ClaimNextAsync(default))!;
            var processing = new EfDocumentProcessingStore(db, new EfDocumentCatalogStore(db), jobs, options: options);
            await processing.SetStageAsync(claim, ProcessingJobStage.Chunking, default);
            await processing.PublishRefreshAsync(claim, snapshot, default);
            if (indexing) await processing.SetStageAsync(claim, ProcessingJobStage.Indexing, default);
            await jobs.CompleteInterruptedAsync(claim, ProcessingInterruption.WorkerStopping, newHash, newKey, default);
        }
        await using (var db = isolated.CreateContext())
        {
            var attempts = await db.ProcessingJobs.OrderBy(j => j.Attempt).ToArrayAsync();
            Assert.Equal(indexing ? 1 : 2, attempts.Length);
            Assert.Equal(ProcessingJobState.Failed, attempts[0].Status);
            if (!indexing)
            {
                Assert.Equal(ProcessingJobState.Queued, attempts[1].Status);
                Assert.Equal(newHash, attempts[1].ContentHash);
                Assert.Equal(newKey, attempts[1].ExtractionKey);
                Assert.Equal(2, attempts[1].DocumentAccessVersion);
                Assert.Equal(newHash, (await db.ProcessingJobRefreshes.SingleAsync(r => r.JobId == attempts[1].Id)).InputContentHash);
            }
        }
        if (!indexing)
        {
            await using var db = isolated.CreateContext();
            var jobs = new EfProcessingJobStore(db, options: options);
            var catalog = new EfDocumentCatalogStore(db);
            var processing = new EfDocumentProcessingStore(db, catalog, jobs, new SnapshotFiles(newHash), options);
            var index = new RecordingIndex();
            var service = new DocumentProcessingService(catalog, processing, jobs, new SnapshotReader(snapshot), index, executor: new ImmediateInferenceExecutor());
            Assert.True(await service.ProcessNextAsync(default));
            var retried = await db.ProcessingJobs.AsNoTracking().SingleAsync(j => j.Attempt == 2);
            Assert.Equal(ProcessingJobState.Succeeded, retried.Status);
            Assert.NotEqual(claim.Token, retried.ClaimToken);
            Assert.Equal(newHash, Assert.Single(index.Documents).ContentHash);
        }
    }

    private sealed class SnapshotReader(DocumentContentSnapshot snapshot) : IDocumentContentReader
    {
        public Task<DocumentContentSnapshot> ReadAsync(string relativePath, CancellationToken token) => Task.FromResult(snapshot);
        public async Task<DocumentContentSnapshot> ReadAsync(string relativePath, Func<CancellationToken, Task> beforeChunking, CancellationToken token)
        { await beforeChunking(token); return snapshot; }
    }
    private sealed class SnapshotFiles(string hash) : IDocumentFileReader
    {
        public Task<DocumentFileSnapshot?> ReadAsync(string relativePath, CancellationToken token) =>
            Task.FromResult<DocumentFileSnapshot?>(new([], hash, "retry.txt"));
    }
    private sealed class RecordingIndex : IDocumentIndex
    {
        internal List<SourceDocument> Documents { get; } = [];
        public async Task<int> IndexAsync(SourceDocument document, Func<CancellationToken, Task> validate, CancellationToken token)
        { await validate(token); Documents.Add(document); await validate(token); return document.Fragments!.Count; }
        public Task RemoveAsync(Guid documentId, Func<CancellationToken, Task> validate, CancellationToken token) => throw new NotSupportedException();
    }
}
