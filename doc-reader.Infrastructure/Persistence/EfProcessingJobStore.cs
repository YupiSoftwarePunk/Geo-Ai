using System.Text.Json;
using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfProcessingJobStore(ChatDbContext database, IRuntimeSettings? settings = null, doc_reader.Infrastructure.Configuration.BackendOptions? options = null) : IProcessingJobStore
{
    private static readonly string[] ManagerRoles = SystemRoles.All.Where(role => Permissions.Allows(role, Permissions.ManageAssignedKnowledge)).ToArray();

    // Management metadata is independent of document-content ACL; current source assignment is mandatory.
    private IQueryable<ProcessingJob> Managed(Guid actorId) => database.ProcessingJobs.AsNoTracking().Where(job =>
        database.Users.Any(actor => actor.Id == actorId && ManagerRoles.Contains(actor.Role)) &&
        database.DocumentKnowledgeSources.Any(link => link.DocumentId == job.DocumentId && link.KnowledgeSourceId == job.KnowledgeSourceId) &&
        database.KnowledgeSources.Any(source => source.Id == job.KnowledgeSourceId &&
            (source.Users.Any(access => access.UserId == actorId) || source.Groups.Any(access =>
                database.GroupMemberships.Any(member => member.UserId == actorId && member.GroupId == access.GroupId)))))
        .Select(job => new ProcessingJob
        {
            Id = job.Id,
            DocumentId = job.DocumentId,
            KnowledgeSourceId = job.KnowledgeSourceId,
            Kind = job.Kind,
            Status = job.Status,
            Stage = job.Stage,
            Attempt = job.Attempt,
            CreatedAtUtc = job.CreatedAtUtc,
            StartedAtUtc = job.StartedAtUtc,
            FinishedAtUtc = job.FinishedAtUtc,
            Warnings = job.Warnings,
            Failure = job.Failure,
            ContentHash = job.ContentHash,
            ExtractionKey = job.ExtractionKey,
            IndexedFragments = job.IndexedFragments
        });

    public async Task<IReadOnlyList<ProcessingJob>> ListManagedAsync(Guid actorId, int offset, int limit, CancellationToken token) =>
        await Managed(actorId).OrderByDescending(job => job.CreatedAtUtc).ThenBy(job => job.Id).Skip(offset).Take(limit).ToArrayAsync(token);

    public Task<ProcessingJob?> FindManagedAsync(Guid actorId, Guid jobId, CancellationToken token) =>
        Managed(actorId).SingleOrDefaultAsync(job => job.Id == jobId, token);

    public async Task<IReadOnlyList<DocumentFileVersion>> ListDocumentFileVersionsAsync(Guid documentId, int offset, int limit, CancellationToken token)
    {
        if (documentId == Guid.Empty || offset < 0 || limit <= 0) throw new ArgumentException("Invalid version request.");
        return await database.Database.SqlQuery<DocumentFileVersion>($"SELECT \"ContentHash\", octet_length(\"Content\")::bigint AS \"SizeBytes\", \"CreatedAtUtc\" FROM document_version_bytes WHERE \"DocumentId\" = {documentId} ORDER BY \"CreatedAtUtc\" DESC, \"ContentHash\" OFFSET {offset} LIMIT {limit}").ToArrayAsync(token);
    }

    public async Task<IReadOnlyList<DocumentProcessingAttempt>> ListManagedDocumentAttemptsAsync(Guid actorId, Guid documentId, int offset, int limit, CancellationToken token)
    {
        if (actorId == Guid.Empty || documentId == Guid.Empty || offset < 0 || limit <= 0) throw new ArgumentException("Invalid document history request.");
        var jobs = await Managed(actorId).Where(job => job.DocumentId == documentId)
            .OrderByDescending(job => job.Attempt).ThenBy(job => job.Id).Skip(offset).Take(limit).ToArrayAsync(token);
        var ids = jobs.Select(job => job.Id).ToArray();
        var snapshots = await database.ProcessingJobRefreshes.AsNoTracking().Where(item => ids.Contains(item.JobId))
            .ToDictionaryAsync(item => item.JobId, token);
        return jobs.Select(job => snapshots.TryGetValue(job.Id, out var refresh)
            ? new DocumentProcessingAttempt(job, refresh.InputContentHash, refresh.ContentHash, refresh.ExtractionKey)
            : new DocumentProcessingAttempt(job, job.ContentHash,
                job.Status is ProcessingJobState.Succeeded or ProcessingJobState.SucceededWithWarnings ? job.ContentHash : null,
                job.Status is ProcessingJobState.Succeeded or ProcessingJobState.SucceededWithWarnings ? job.ExtractionKey : null)).ToArray();
    }

    private Task<bool> CanManageAsync(Guid? actorId, Guid documentId, Guid sourceId, CancellationToken token) =>
        database.Documents.AnyAsync(document => document.Id == documentId && document.IsEnabled &&
            document.KnowledgeSources.Any(link => link.KnowledgeSourceId == sourceId) &&
            database.KnowledgeSources.Any(source => source.Id == sourceId && source.IsEnabled &&
                database.Users.Any(actor => actor.Id == actorId && ManagerRoles.Contains(actor.Role)) &&
                (source.Users.Any(access => access.UserId == actorId) || source.Groups.Any(access =>
                    database.GroupMemberships.Any(member => member.GroupId == access.GroupId && member.UserId == actorId)))), token);

    public Task<ProcessingJob> EnqueueAsync(Guid actorId, Guid documentId, Guid? sourceId, Guid? retryJobId, string requestId, CancellationToken token) =>
        EnqueueCoreAsync(actorId, documentId, sourceId, retryJobId, requestId, false, token);

    public Task<ProcessingJob> EnqueueRefreshAsync(Guid actorId, Guid documentId, Guid? sourceId, string requestId, CancellationToken token) =>
        EnqueueCoreAsync(actorId, documentId, sourceId, null, requestId, true, token);

    private async Task<ProcessingJob> EnqueueCoreAsync(Guid actorId, Guid documentId, Guid? sourceId, Guid? retryJobId, string requestId, bool refresh, CancellationToken token)
    {
        await using var transaction = database.Database.CurrentTransaction is null ? await database.Database.BeginTransactionAsync(token) : null;
        // Serializes attempts for one document; no external IO is performed in this transaction.
        var document = await database.Documents.FromSqlInterpolated($"SELECT * FROM documents WHERE \"Id\" = {documentId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(token) ?? throw new ResourceAccessDeniedException();
        if (!document.IsEnabled) throw new ResourceAccessDeniedException();
        if (await database.Database.SqlQuery<Guid>($"SELECT \"DocumentId\" AS \"Value\" FROM document_index_removals WHERE \"DocumentId\" = {documentId}").AnyAsync(token))
            throw new ProcessingJobConflictException();
        var sources = await database.KnowledgeSources.Where(source => source.IsEnabled &&
            (!sourceId.HasValue || source.Id == sourceId.Value) &&
            database.DocumentKnowledgeSources.Any(link => link.DocumentId == documentId && link.KnowledgeSourceId == source.Id) &&
            database.Users.Any(actor => actor.Id == actorId && ManagerRoles.Contains(actor.Role)) &&
            (source.Users.Any(access => access.UserId == actorId) || source.Groups.Any(access =>
                database.GroupMemberships.Any(member => member.UserId == actorId && member.GroupId == access.GroupId))))
            .OrderBy(source => source.Id).Select(source => source.Id).Take(2).ToArrayAsync(token);
        if (sources.Length == 0) throw new ResourceAccessDeniedException();
        if (sources.Length > 1) throw new ProcessingJobConflictException();
        var selectedSourceId = sources.Single();
        await KnowledgeWriteAuthorization.RequireManagerAsync(database, actorId, selectedSourceId, token, exclusive: false);
        if (!await CanManageAsync(actorId, documentId, selectedSourceId, token)) throw new ResourceAccessDeniedException();
        var previous = await database.ProcessingJobs.AsNoTracking().Where(job => job.DocumentId == documentId)
            .OrderByDescending(job => job.Attempt).FirstOrDefaultAsync(token);
        if (previous?.Status is ProcessingJobState.Queued or ProcessingJobState.Processing ||
            retryJobId.HasValue && (previous?.Id != retryJobId || previous.Status != ProcessingJobState.Failed || previous.KnowledgeSourceId != selectedSourceId))
            throw new ProcessingJobConflictException();
        var retryInput = retryJobId.HasValue ? await database.ProcessingJobRefreshes.AsNoTracking()
            .Where(item => item.JobId == retryJobId.Value).Select(item => item.InputContentHash).SingleOrDefaultAsync(token) : null;
        if (!refresh && retryInput is null && (document.ExtractionKey is null || !await database.DocumentFragments.AnyAsync(fragment => fragment.DocumentId == documentId &&
                fragment.ContentHash == document.ContentHash && fragment.ExtractionKey == document.ExtractionKey, token)))
            throw new ProcessingJobConflictException();
        var job = new ProcessingJob
        {
            DocumentId = documentId,
            KnowledgeSourceId = selectedSourceId,
            RequestedByUserId = actorId,
            PreviousJobId = previous?.Id,
            Attempt = checked((previous?.Attempt ?? 0) + 1),
            ContentHash = document.ContentHash,
            ExtractionKey = document.ExtractionKey,
            DocumentAccessVersion = document.AccessVersion
        };
        database.ProcessingJobs.Add(job);
        if (retryInput is not null) database.ProcessingJobRefreshes.Add(new ProcessingJobRefresh { JobId = job.Id, InputContentHash = retryInput });
        AddAudit(job, actorId, "processing_job.queued", requestId);
        await database.SaveChangesAsync(token);
        if (transaction is not null) await transaction.CommitAsync(token);
        return job;
    }

    public async Task<ProcessingJobClaim?> ClaimNextAsync(CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        // Serialize capacity checks across backend instances sharing this database.
        // The transaction-scoped lock is released immediately after the claim commits.
        await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(1195721033, 1111830836)", token);
        var maximum = await database.Set<SystemSettings>().AsNoTracking()
            .Select(value => value.MaxConcurrentJobs).SingleAsync(token) ?? 1;
        if (await database.ProcessingJobs.CountAsync(job => job.Status == ProcessingJobState.Processing, token) >= maximum)
            return null;
        var rows = await database.ProcessingJobs.FromSqlRaw("SELECT * FROM processing_jobs WHERE \"Status\" = 'Queued' ORDER BY \"CreatedAtUtc\", \"Id\" LIMIT 1 FOR UPDATE SKIP LOCKED")
            .ToListAsync(token);
        var job = rows.SingleOrDefault();
        if (job is null) return null;
        var document = await database.Documents.AsNoTracking().SingleAsync(document => document.Id == job.DocumentId, token);
        if (!await CanManageAsync(job.RequestedByUserId, job.DocumentId, job.KnowledgeSourceId, token))
            job.Finish(ProcessingFailure.AccessRevoked, [], null, DateTime.UtcNow);
        else if (!Matches(job, document)) job.Finish(ProcessingFailure.DocumentChanged, [], null, DateTime.UtcNow);
        else
        {
            var current = settings is null ? null : await settings.ReadAsync(token);
            var timeout = current?.ModelTimeoutSeconds is int seconds ? TimeSpan.FromSeconds(seconds) : options?.InferenceRequests.RequestTimeout ?? TimeSpan.FromSeconds(600);
            job.Start(Guid.NewGuid(), DateTime.UtcNow); job.DeadlineAtUtc = job.StartedAtUtc + timeout;
        }
        AddAudit(job, null, job.Status == ProcessingJobState.Processing ? "processing_job.started" : "processing_job.failed", "job-" + Guid.NewGuid().ToString("N"));
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return job.Status == ProcessingJobState.Processing ? new(job.Id, job.ClaimToken!.Value, job.DocumentId, job.ContentHash, job.ExtractionKey, job.DeadlineAtUtc) : null;
    }

    public Task<ProcessingJob> CompleteAsync(ProcessingJobClaim claim, ProcessingFailure? failure, IReadOnlyList<ProcessingWarning> warnings,
        int? indexedFragments, string? observedContentHash, string? observedExtractionKey, CancellationToken token) =>
        CompleteCoreAsync(claim, failure, warnings, indexedFragments, observedContentHash, observedExtractionKey, null, token);

    public Task<ProcessingJob> CompleteInterruptedAsync(ProcessingJobClaim claim, ProcessingInterruption reason,
        string? observedContentHash, string? observedExtractionKey, CancellationToken token)
    {
        if (!Enum.IsDefined(reason)) throw new ArgumentOutOfRangeException(nameof(reason));
        return CompleteCoreAsync(claim, ProcessingFailure.ProcessingFailed, [], null, observedContentHash, observedExtractionKey, reason, token);
    }

    private async Task<ProcessingJob> CompleteCoreAsync(ProcessingJobClaim claim, ProcessingFailure? failure, IReadOnlyList<ProcessingWarning> warnings,
        int? indexedFragments, string? observedContentHash, string? observedExtractionKey, ProcessingInterruption? interruption, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var job = await database.ProcessingJobs.FromSqlInterpolated($"SELECT * FROM processing_jobs WHERE \"Id\" = {claim.JobId} FOR UPDATE")
            .SingleOrDefaultAsync(token) ?? throw new ProcessingJobConflictException();
        await database.Entry(job).ReloadAsync(token);
        if (job.ClaimToken != claim.Token || job.DocumentId != claim.DocumentId || job.ContentHash != claim.ContentHash || job.ExtractionKey != claim.ExtractionKey)
            throw new ProcessingJobConflictException();
        if (job.Status is not ProcessingJobState.Processing) return job; // Same internal claim: first terminal result wins.
        var document = await database.Documents.FromSqlInterpolated($"SELECT * FROM documents WHERE \"Id\" = {job.DocumentId} FOR SHARE")
            .AsNoTracking().SingleAsync(token);
        if (!await CanManageAsync(job.RequestedByUserId, job.DocumentId, job.KnowledgeSourceId, token)) failure = ProcessingFailure.AccessRevoked;
        else if (!failure.HasValue && job.DeadlineAtUtc is { } deadline && deadline <= DateTime.UtcNow) failure = ProcessingFailure.ProcessingFailed;
        else if (!await MatchesOutputAsync(job, document, observedContentHash, observedExtractionKey, indexedFragments, failure.HasValue, token))
            failure = ProcessingFailure.DocumentChanged;
        var interruptedStage = job.Stage;
        job.Finish(failure, warnings.Distinct().Select(warning => warning.ToString()).Order(StringComparer.Ordinal).ToArray(), indexedFragments, DateTime.UtcNow);
        AddAudit(job, null, job.Status == ProcessingJobState.Failed ? "processing_job.failed" : "processing_job.completed", "job-" + Guid.NewGuid().ToString("N"),
            failure == ProcessingFailure.ProcessingFailed ? interruption : null, failure.HasValue ? interruptedStage : null);
        await database.SaveChangesAsync(token);
        if (interruption is not null && failure == ProcessingFailure.ProcessingFailed)
            await InterruptedJobRetry.TryEnqueueAsync(database, job, interruptedStage, options?.DocumentJobAutoRetryLimit, token);
        await transaction.CommitAsync(token);
        return job;
    }

    private static bool Matches(ProcessingJob job, Document document) => job.ContentHash == document.ContentHash &&
        job.ExtractionKey == document.ExtractionKey && job.DocumentAccessVersion == document.AccessVersion;

    private async Task<bool> MatchesOutputAsync(ProcessingJob job, Document document, string? observedHash, string? observedKey,
        int? indexedFragments, bool failed, CancellationToken token)
    {
        var output = await database.ProcessingJobRefreshes.AsNoTracking().SingleOrDefaultAsync(item => item.JobId == job.Id, token);
        var hash = output?.ContentHash ?? job.ContentHash;
        var key = output?.ExtractionKey ?? job.ExtractionKey;
        var version = output?.AccessVersion ?? job.DocumentAccessVersion;
        if (document.ContentHash != hash || document.ExtractionKey != key || document.AccessVersion != version) return false;
        if (failed) return true;
        return observedHash == hash && observedKey == key && indexedFragments ==
            await database.DocumentFragments.CountAsync(fragment => fragment.DocumentId == job.DocumentId && fragment.ContentHash == hash && fragment.ExtractionKey == key, token);
    }

    private void AddAudit(ProcessingJob job, Guid? actor, string action, string requestId, ProcessingInterruption? interruption = null,
        ProcessingJobStage? interruptedStage = null) => database.AuditEvents.Add(new AuditEvent
    {
        ActorUserId = actor,
        EntityType = "processing_job",
        EntityId = job.Id.ToString(),
        Action = action,
        RequestId = requestId,
        Changes = JsonSerializer.Serialize(new
        {
            job.DocumentId,
            job.KnowledgeSourceId,
            job.RequestedByUserId,
            job.Attempt,
            Status = job.Status.ToString(),
            Failure = job.Failure?.ToString(),
            Interruption = interruption?.ToString(),
            InterruptedStage = interruptedStage?.ToString(),
            job.IndexedFragments,
            job.Warnings
        })
    });
}
