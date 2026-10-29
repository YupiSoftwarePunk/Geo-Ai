using System.Text.Json;
using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfProcessingJobStore(ChatDbContext database) : IProcessingJobStore
{
    private static readonly string[] ManagerRoles = SystemRoles.All.Where(role => Permissions.Allows(role, Permissions.ManageAssignedKnowledge)).ToArray();

    private Task<bool> CanManageAsync(Guid? actorId, Guid documentId, Guid sourceId, CancellationToken token) =>
        database.Documents.AnyAsync(document => document.Id == documentId && document.IsEnabled &&
            document.KnowledgeSources.Any(link => link.KnowledgeSourceId == sourceId) &&
            database.KnowledgeSources.Any(source => source.Id == sourceId && source.IsEnabled &&
                database.Users.Any(actor => actor.Id == actorId && ManagerRoles.Contains(actor.Role)) &&
                (source.Users.Any(access => access.UserId == actorId) || source.Groups.Any(access =>
                    database.GroupMemberships.Any(member => member.GroupId == access.GroupId && member.UserId == actorId)))), token);

    public async Task<ProcessingJob> EnqueueAsync(Guid actorId, Guid documentId, Guid sourceId, Guid? retryJobId, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        // Serializes attempts for one document; no external IO is performed in this transaction.
        var document = await database.Documents.FromSqlInterpolated($"SELECT * FROM documents WHERE \"Id\" = {documentId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(token) ?? throw new ResourceAccessDeniedException();
        await KnowledgeWriteAuthorization.RequireManagerAsync(database, actorId, sourceId, token);
        if (!await CanManageAsync(actorId, documentId, sourceId, token)) throw new ResourceAccessDeniedException();
        if (document.ExtractionKey is null || !await database.DocumentFragments.AnyAsync(fragment => fragment.DocumentId == documentId &&
                fragment.ContentHash == document.ContentHash && fragment.ExtractionKey == document.ExtractionKey, token))
            throw new ProcessingJobConflictException();
        var previous = await database.ProcessingJobs.AsNoTracking().Where(job => job.DocumentId == documentId)
            .OrderByDescending(job => job.Attempt).FirstOrDefaultAsync(token);
        if (previous?.Status is ProcessingJobState.Queued or ProcessingJobState.Processing ||
            retryJobId.HasValue && (previous?.Id != retryJobId || previous.Status != ProcessingJobState.Failed || previous.KnowledgeSourceId != sourceId))
            throw new ProcessingJobConflictException();
        var job = new ProcessingJob
        {
            DocumentId = documentId,
            KnowledgeSourceId = sourceId,
            RequestedByUserId = actorId,
            PreviousJobId = previous?.Id,
            Attempt = checked((previous?.Attempt ?? 0) + 1),
            ContentHash = document.ContentHash,
            ExtractionKey = document.ExtractionKey,
            DocumentAccessVersion = document.AccessVersion
        };
        database.ProcessingJobs.Add(job);
        AddAudit(job, actorId, "processing_job.queued", requestId);
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return job;
    }

    public async Task<ProcessingJobClaim?> ClaimNextAsync(CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var rows = await database.ProcessingJobs.FromSqlRaw("SELECT * FROM processing_jobs WHERE \"Status\" = 'Queued' ORDER BY \"CreatedAtUtc\", \"Id\" LIMIT 1 FOR UPDATE SKIP LOCKED")
            .ToListAsync(token);
        var job = rows.SingleOrDefault();
        if (job is null) return null;
        var document = await database.Documents.AsNoTracking().SingleAsync(document => document.Id == job.DocumentId, token);
        if (!await CanManageAsync(job.RequestedByUserId, job.DocumentId, job.KnowledgeSourceId, token))
            job.Finish(ProcessingFailure.AccessRevoked, [], null, DateTime.UtcNow);
        else if (!Matches(job, document)) job.Finish(ProcessingFailure.DocumentChanged, [], null, DateTime.UtcNow);
        else job.Start(Guid.NewGuid(), DateTime.UtcNow);
        AddAudit(job, null, job.Status == ProcessingJobState.Processing ? "processing_job.started" : "processing_job.failed", "job-" + Guid.NewGuid().ToString("N"));
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return job.Status == ProcessingJobState.Processing ? new(job.Id, job.ClaimToken!.Value, job.DocumentId, job.ContentHash, job.ExtractionKey) : null;
    }

    public async Task<ProcessingJob> CompleteAsync(ProcessingJobClaim claim, ProcessingFailure? failure, IReadOnlyList<ProcessingWarning> warnings,
        int? indexedFragments, string? observedContentHash, string? observedExtractionKey, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var job = await database.ProcessingJobs.FromSqlInterpolated($"SELECT * FROM processing_jobs WHERE \"Id\" = {claim.JobId} FOR UPDATE")
            .SingleOrDefaultAsync(token) ?? throw new ProcessingJobConflictException();
        if (job.ClaimToken != claim.Token || job.DocumentId != claim.DocumentId || job.ContentHash != claim.ContentHash || job.ExtractionKey != claim.ExtractionKey)
            throw new ProcessingJobConflictException();
        if (job.Status is not ProcessingJobState.Processing) return job; // Same internal claim: first terminal result wins.
        var document = await database.Documents.FromSqlInterpolated($"SELECT * FROM documents WHERE \"Id\" = {job.DocumentId} FOR SHARE")
            .AsNoTracking().SingleAsync(token);
        if (!await CanManageAsync(job.RequestedByUserId, job.DocumentId, job.KnowledgeSourceId, token)) failure = ProcessingFailure.AccessRevoked;
        else if (!Matches(job, document) || !failure.HasValue &&
                 (observedContentHash != job.ContentHash || observedExtractionKey != job.ExtractionKey || indexedFragments !=
                  await database.DocumentFragments.CountAsync(fragment => fragment.DocumentId == job.DocumentId && fragment.ContentHash == job.ContentHash && fragment.ExtractionKey == job.ExtractionKey, token)))
            failure = ProcessingFailure.DocumentChanged;
        job.Finish(failure, warnings.Distinct().Select(warning => warning.ToString()).Order(StringComparer.Ordinal).ToArray(), indexedFragments, DateTime.UtcNow);
        AddAudit(job, null, job.Status == ProcessingJobState.Failed ? "processing_job.failed" : "processing_job.completed", "job-" + Guid.NewGuid().ToString("N"));
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return job;
    }

    private static bool Matches(ProcessingJob job, Document document) => job.ContentHash == document.ContentHash &&
        job.ExtractionKey == document.ExtractionKey && job.DocumentAccessVersion == document.AccessVersion;

    private void AddAudit(ProcessingJob job, Guid? actor, string action, string requestId) => database.AuditEvents.Add(new AuditEvent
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
            job.IndexedFragments,
            job.Warnings
        })
    });
}
