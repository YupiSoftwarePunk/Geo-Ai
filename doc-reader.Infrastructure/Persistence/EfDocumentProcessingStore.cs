using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;
namespace doc_reader.Infrastructure.Persistence;

public sealed class EfDocumentProcessingStore(ChatDbContext database, IDocumentCatalogStore documents, IProcessingJobStore jobs, IDocumentFileReader? files = null,
    doc_reader.Infrastructure.Configuration.BackendOptions? options = null) : IDocumentProcessingStore
{
    public async Task<ProcessingJob> EnqueueRefreshAsync(Guid actorId, Guid documentId, Guid? sourceId, string requestId, CancellationToken token)
    {
        var entry = await documents.FindAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
        var assignedSources = await database.KnowledgeSources.AsNoTracking().Where(source => source.IsEnabled &&
            (!sourceId.HasValue || source.Id == sourceId.Value) &&
            database.DocumentKnowledgeSources.Any(link => link.DocumentId == documentId && link.KnowledgeSourceId == source.Id) &&
            (source.Users.Any(access => access.UserId == actorId) || source.Groups.Any(access =>
                database.GroupMemberships.Any(member => member.UserId == actorId && member.GroupId == access.GroupId))))
            .Select(source => source.Id).Take(2).ToArrayAsync(token);
        if (assignedSources.Length == 0) throw new ResourceAccessDeniedException();
        if (assignedSources.Length > 1) throw new doc_reader.Application.Exceptions.ProcessingJobConflictException();
        var input = await (files ?? throw new InvalidOperationException("File snapshot reader is unavailable."))
            .ReadAsync(entry.Document.RelativePath, token) ?? throw new DocumentFileUnavailableException();
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var document = await DocumentWriteAuthorization.RequireManagerAsync(database, actorId, documentId, token);
        if (!document.IsEnabled) throw new ResourceAccessDeniedException();
        if (document.AccessVersion != entry.Document.AccessVersion || document.RelativePath != entry.Document.RelativePath) throw new DocumentFileChangedException();
        var job = await jobs.EnqueueRefreshAsync(actorId, documentId, sourceId, requestId, token);
        database.ProcessingJobRefreshes.Add(new ProcessingJobRefresh { JobId = job.Id, InputContentHash = input.ContentHash });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return job;
    }

    public async Task<SourceDocument> PublishRefreshAsync(ProcessingJobClaim claim, DocumentContentSnapshot snapshot, CancellationToken token)
    {
        var refresh = await database.ProcessingJobRefreshes.AsNoTracking().SingleOrDefaultAsync(item => item.JobId == claim.JobId, token);
        if (refresh is null)
        {
            if (snapshot.ContentHash != claim.ContentHash || snapshot.ExtractionKey != claim.ExtractionKey) throw new DocumentFileChangedException();
            return await ReadWorkAsync(claim, token);
        }
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var job = await database.ProcessingJobs.FromSqlInterpolated($"SELECT * FROM processing_jobs WHERE \"Id\" = {claim.JobId} FOR UPDATE")
            .SingleOrDefaultAsync(token) ?? throw new DocumentFileChangedException();
        await database.Entry(job).ReloadAsync(token);
        var (currentJob, _) = await ReadClaim(claim, token);
        var output = await database.ProcessingJobRefreshes.SingleAsync(item => item.JobId == claim.JobId, token);
        if (output.AccessVersion is not null) throw new DocumentFileChangedException();
        if (snapshot.ContentHash != output.InputContentHash) throw new DocumentFileChangedException();
        var actorId = currentJob.RequestedByUserId ?? throw new ResourceAccessDeniedException();
        var source = await KnowledgeWriteAuthorization.RequireManagerAsync(database, actorId, currentJob.KnowledgeSourceId, token, exclusive: false);
        if (!source.IsEnabled) throw new ResourceAccessDeniedException();
        await documents.RefreshAsync(actorId, claim.DocumentId, snapshot, "job-" + claim.JobId.ToString("N"), token);
        var version = await database.Documents.AsNoTracking().Where(item => item.Id == claim.DocumentId).Select(item => item.AccessVersion).SingleAsync(token);
        output.ContentHash = snapshot.ContentHash;
        output.ExtractionKey = snapshot.ExtractionKey;
        output.AccessVersion = version;
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return await ReadWorkAsync(claim, token);
    }
    public sealed class PendingIndexRemoval
    {
        public Guid DocumentId { get; set; }
        public Guid ActorId { get; set; }
        public string RequestId { get; set; } = "";
    }

    public sealed class PendingSourceDeletion
    {
        public Guid DocumentId { get; set; }
        public Guid ActorId { get; set; }
        public string RequestId { get; set; } = "";
        public string RelativePath { get; set; } = "";
        public string ContentHash { get; set; } = "";
        public DateTime? CompletedAtUtc { get; set; }
    }

    public async Task DeleteSourceAsync(Guid actorId, Guid documentId, string requestId,
        Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token)
    {
        await using (var transaction = await database.Database.BeginTransactionAsync(token))
        {
            var document = await DocumentWriteAuthorization.RequireManagerAsync(database, actorId, documentId, token);
            var existing = await database.Database.SqlQuery<PendingSourceDeletion>($"SELECT * FROM document_source_deletions WHERE \"DocumentId\" = {documentId}").SingleOrDefaultAsync(token);
            if (existing is null)
            {
                if (await database.ProcessingJobs.AnyAsync(job => job.DocumentId == documentId && (job.Status == ProcessingJobState.Queued || job.Status == ProcessingJobState.Processing), token) ||
                    await database.Database.SqlQuery<Guid>($"SELECT \"DocumentId\" AS \"Value\" FROM document_index_removals WHERE \"DocumentId\" = {documentId}").AnyAsync(token))
                    throw new ProcessingJobConflictException();
                var archived = await database.Database.SqlQuery<byte[]>($"SELECT \"Content\" AS \"Value\" FROM document_version_bytes WHERE \"DocumentId\" = {documentId} AND \"ContentHash\" = {document.ContentHash}").SingleOrDefaultAsync(token);
                if (archived is null || Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(archived)) != document.ContentHash)
                    throw new ProcessingJobConflictException();
                document.IsEnabled = false;
                document.AccessVersion = checked(document.AccessVersion + 1);
                Audit(actorId, document, "document.source_deletion_requested", requestId);
                await database.SaveChangesAsync(token);
                await database.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO document_source_deletions (\"DocumentId\", \"ActorId\", \"RequestId\", \"RelativePath\", \"ContentHash\") VALUES ({documentId}, {actorId}, {requestId}, {document.RelativePath}, {document.ContentHash})", token);
            }
            await transaction.CommitAsync(token);
        }
        await CompleteSourceDeletionAsync(documentId, actorId, requestId, remove, token);
    }

    public async Task<bool> RecoverSourceDeletionAsync(Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token)
    {
        Guid? after = null;
        while (true)
        {
            var pending = after is null
                ? await database.Database.SqlQueryRaw<PendingSourceDeletion>("SELECT * FROM document_source_deletions WHERE \"CompletedAtUtc\" IS NULL ORDER BY \"DocumentId\" LIMIT 1").FirstOrDefaultAsync(token)
                : await database.Database.SqlQuery<PendingSourceDeletion>($"SELECT * FROM document_source_deletions WHERE \"CompletedAtUtc\" IS NULL AND \"DocumentId\" > {after.Value} ORDER BY \"DocumentId\" LIMIT 1").FirstOrDefaultAsync(token);
            if (pending is null) return false;
            try
            {
                await CompleteSourceDeletionAsync(pending.DocumentId, pending.ActorId, pending.RequestId, remove, token);
                return true;
            }
            catch (ResourceAccessDeniedException) { after = pending.DocumentId; }
            catch (DocumentFileChangedException) { after = pending.DocumentId; }
        }
    }

    private async Task CompleteSourceDeletionAsync(Guid documentId, Guid actorId, string requestId,
        Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var document = await DocumentWriteAuthorization.RequireManagerAsync(database, actorId, documentId, token);
        var pending = await database.Database.SqlQuery<PendingSourceDeletion>($"SELECT * FROM document_source_deletions WHERE \"DocumentId\" = {documentId}").SingleOrDefaultAsync(token);
        if (pending is null || pending.CompletedAtUtc.HasValue) { await transaction.CommitAsync(token); return; }
        if (document.IsEnabled || document.RelativePath != pending.RelativePath || document.ContentHash != pending.ContentHash)
            throw new DocumentFileChangedException();
        await remove(new SourceDocument(pending.RelativePath, "", documentId, pending.ContentHash, document.AccessVersion, actorId), token);
        await database.Database.ExecuteSqlInterpolatedAsync($"UPDATE document_source_deletions SET \"CompletedAtUtc\" = {DateTime.UtcNow} WHERE \"DocumentId\" = {documentId} AND \"CompletedAtUtc\" IS NULL", token);
        Audit(actorId, document, "document.source_deleted", requestId);
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task RemoveIndexExclusiveAsync(Guid actorId, Guid documentId, string requestId,
        Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token)
    {
        await using (var transaction = await database.Database.BeginTransactionAsync(token))
        {
            var document = await DocumentWriteAuthorization.RequireManagerAsync(database, actorId, documentId, token);
            if (await database.Database.SqlQuery<Guid>($"SELECT \"DocumentId\" AS \"Value\" FROM document_source_deletions WHERE \"DocumentId\" = {documentId} AND \"CompletedAtUtc\" IS NULL").AnyAsync(token))
                throw new ProcessingJobConflictException();
            var pending = await database.Database.SqlQuery<Guid>($"SELECT \"DocumentId\" AS \"Value\" FROM document_index_removals WHERE \"DocumentId\" = {documentId}").AnyAsync(token);
            if (!pending)
            {
                if (await database.ProcessingJobs.AnyAsync(job => job.DocumentId == documentId &&
                    (job.Status == ProcessingJobState.Queued || job.Status == ProcessingJobState.Processing), token))
                    throw new ProcessingJobConflictException();
                document.AccessVersion = checked(document.AccessVersion + 1);
                Audit(actorId, document, "document.index_removal_requested", requestId);
                await database.SaveChangesAsync(token);
                await database.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO document_index_removals (\"DocumentId\", \"ActorId\", \"RequestId\") VALUES ({documentId}, {actorId}, {requestId})", token);
            }
            await transaction.CommitAsync(token);
        }
        await CompleteIndexRemovalAsync(documentId, actorId, requestId, remove, token);
    }

    public async Task<bool> RecoverIndexRemovalAsync(Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token)
    {
        Guid? after = null;
        while (true)
        {
            var pending = after is null
                ? await database.Database.SqlQueryRaw<PendingIndexRemoval>("SELECT \"DocumentId\", \"ActorId\", \"RequestId\" FROM document_index_removals ORDER BY \"DocumentId\" LIMIT 1").FirstOrDefaultAsync(token)
                : await database.Database.SqlQuery<PendingIndexRemoval>($"SELECT \"DocumentId\", \"ActorId\", \"RequestId\" FROM document_index_removals WHERE \"DocumentId\" > {after.Value} ORDER BY \"DocumentId\" LIMIT 1").FirstOrDefaultAsync(token);
            if (pending is null) return false;
            try
            {
                await CompleteIndexRemovalAsync(pending.DocumentId, pending.ActorId, pending.RequestId, remove, token);
                return true;
            }
            catch (ResourceAccessDeniedException)
            {
                // Keep the revoked operation for a currently authorized administrator,
                // while allowing recovery of other documents to continue.
                after = pending.DocumentId;
            }
        }
    }

    private async Task CompleteIndexRemovalAsync(Guid documentId, Guid actorId, string requestId,
        Func<SourceDocument, CancellationToken, Task> remove, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var document = await DocumentWriteAuthorization.RequireManagerAsync(database, actorId, documentId, token);
        if (!await database.Database.SqlQuery<Guid>($"SELECT \"DocumentId\" AS \"Value\" FROM document_index_removals WHERE \"DocumentId\" = {documentId}").AnyAsync(token))
        {
            await transaction.CommitAsync(token);
            return;
        }
        var snapshot = new SourceDocument(document.RelativePath, "", document.Id, document.ContentHash, document.AccessVersion, actorId);
        await remove(snapshot, token);
        await ValidateRemovalAsync(actorId, snapshot, token);
        await database.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM document_index_removals WHERE \"DocumentId\" = {documentId}", token);
        Audit(actorId, document, "document.index_removed", requestId);
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task ValidateRemovalAsync(Guid actorId, SourceDocument document, CancellationToken token)
    {
        var entry = await documents.FindAdministrationAsync(actorId, document.DocumentId!.Value, token) ?? throw new ResourceAccessDeniedException();
        if (entry.Document.AccessVersion != document.AccessVersion) throw new DocumentFileChangedException();
    }

    private async Task<(ProcessingJob Job, Document Document)> ReadClaim(ProcessingJobClaim claim, CancellationToken token)
    {
        var job = await database.ProcessingJobs.AsNoTracking().SingleOrDefaultAsync(job => job.Id == claim.JobId, token);
        if (job is null || job.ClaimToken != claim.Token || job.Status != ProcessingJobState.Processing || job.DocumentId != claim.DocumentId ||
            job.ContentHash != claim.ContentHash || job.ExtractionKey != claim.ExtractionKey) throw new DocumentFileChangedException();
        if (job.DeadlineAtUtc is { } deadline && deadline <= DateTime.UtcNow) throw new OperationCanceledException("Processing deadline expired.");
        var entry = job.RequestedByUserId.HasValue ? await jobs.FindManagedAsync(job.RequestedByUserId.Value, job.Id, token) : null;
        if (entry is null) throw new ResourceAccessDeniedException();
        var document = await database.Documents.AsNoTracking().Include(document => document.Users).Include(document => document.Groups)
            .Include(document => document.KnowledgeSources).AsSplitQuery().SingleAsync(document => document.Id == job.DocumentId, token);
        if (!document.IsEnabled || !await database.KnowledgeSources.AnyAsync(source => source.Id == job.KnowledgeSourceId && source.IsEnabled, token)) throw new ResourceAccessDeniedException();
        var output = await database.ProcessingJobRefreshes.AsNoTracking().SingleOrDefaultAsync(item => item.JobId == claim.JobId, token);
        if (document.AccessVersion != (output?.AccessVersion ?? job.DocumentAccessVersion) ||
            document.ContentHash != (output?.ContentHash ?? claim.ContentHash) || document.ExtractionKey != (output?.ExtractionKey ?? claim.ExtractionKey))
            throw new DocumentFileChangedException();
        return (job, document);
    }

    public async Task ValidateWorkAsync(ProcessingJobClaim claim, CancellationToken token) { await ReadClaim(claim, token); }

    public async Task ValidateSourceAsync(ProcessingJobClaim claim, string contentHash, CancellationToken token)
    {
        var (_, document) = await ReadClaim(claim, token);
        var input = await (files ?? throw new InvalidOperationException("File snapshot reader is unavailable."))
            .ReadAsync(document.RelativePath, token);
        if (input is null || input.ContentHash != contentHash) throw new DocumentFileChangedException();
        await ReadClaim(claim, token);
    }

    public async Task SetStageAsync(ProcessingJobClaim claim, ProcessingJobStage stage, CancellationToken token)
    {
        if (!Enum.IsDefined(stage)) throw new ArgumentOutOfRangeException(nameof(stage));
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var job = await database.ProcessingJobs.FromSqlInterpolated($"SELECT * FROM processing_jobs WHERE \"Id\" = {claim.JobId} FOR UPDATE")
            .SingleOrDefaultAsync(token) ?? throw new DocumentFileChangedException();
        await database.Entry(job).ReloadAsync(token);
        await ValidateWorkAsync(claim, token);
        job.SetStage(stage);
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task<SourceDocument> ReadWorkAsync(ProcessingJobClaim claim, CancellationToken token)
    {
        var (job, document) = await ReadClaim(claim, token);
        var fragments = await database.DocumentFragments.AsNoTracking().Where(fragment => fragment.DocumentId == document.Id &&
            fragment.ContentHash == document.ContentHash && fragment.ExtractionKey == document.ExtractionKey)
            .OrderBy(fragment => fragment.Ordinal)
            .Select(fragment => new SourceFragment(fragment.Text, fragment.Ordinal, fragment.Id, fragment.Page, fragment.Section, fragment.Origin)).ToArrayAsync(token);
        if (fragments.Length == 0 && !await database.ProcessingJobRefreshes.AsNoTracking()
                .AnyAsync(item => item.JobId == claim.JobId && item.AccessVersion == null, token))
            throw new DocumentFileChangedException();
        await ValidateWorkAsync(claim, token);
        return new(document.RelativePath, string.Join(Environment.NewLine, fragments.Select(fragment => fragment.Text)), document.Id, document.ContentHash,
            document.AccessVersion, job.RequestedByUserId, fragments, document.ExtractionKey, document.ModifiedAtUtc,
            IndexAccess: DocumentIndexAccessSnapshot.From(document));
    }

    public async Task RecoverExpiredAsync(DateTime cutoff, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var now = DateTime.UtcNow;
        var expired = await database.ProcessingJobs.FromSqlInterpolated($"SELECT * FROM processing_jobs WHERE \"Status\" = 'Processing' AND ((\"DeadlineAtUtc\" IS NOT NULL AND \"DeadlineAtUtc\" < {now}) OR (\"DeadlineAtUtc\" IS NULL AND \"StartedAtUtc\" < {cutoff})) FOR UPDATE SKIP LOCKED").ToArrayAsync(token);
        foreach (var job in expired)
        {
            await database.Entry(job).ReloadAsync(token);
            if (job.Status != ProcessingJobState.Processing) continue;
            var interruptedStage = job.Stage;
            job.Finish(ProcessingFailure.ProcessingFailed, [], null, DateTime.UtcNow);
            database.AuditEvents.Add(new AuditEvent
            {
                EntityType = "processing_job",
                EntityId = job.Id.ToString(),
                Action = "processing_job.failed",
                RequestId = "expired-" + Guid.NewGuid().ToString("N"),
                Changes = JsonSerializer.Serialize(new { Failure = "ProcessingFailed", Interruption = "LeaseExpired", InterruptedStage = interruptedStage?.ToString() })
            });
            await database.SaveChangesAsync(token);
            await InterruptedJobRetry.TryEnqueueAsync(database, job, interruptedStage, options?.DocumentJobAutoRetryLimit, token);
        }
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
    }

    private void Audit(Guid actorId, Document document, string action, string requestId) => database.AuditEvents.Add(new AuditEvent
    { ActorUserId = actorId, EntityId = document.Id.ToString(), Action = action, RequestId = requestId, Changes = JsonSerializer.Serialize(new { document.AccessVersion }) });
}
