using System.Text.Json;
using doc_reader.Application.Authorization;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

// The caller has locked and failed the original attempt inside its transaction.
// Never retry after indexing begins: an unfenced Qdrant request may still
// complete after the old PostgreSQL claim expires. A committed publication is
// safe to retry only while the prior claim was fenced before indexing began.
internal static class InterruptedJobRetry
{
    private static readonly string[] ManagerRoles = SystemRoles.All.Where(role => Permissions.Allows(role, Permissions.ManageAssignedKnowledge)).ToArray();

    internal static async Task TryEnqueueAsync(ChatDbContext db, ProcessingJob previous, ProcessingJobStage? interruptedStage,
        int? retryLimit, CancellationToken token)
    {
        if (retryLimit is not > 0 || previous.Attempt > retryLimit || previous.Attempt == int.MaxValue ||
            interruptedStage is ProcessingJobStage.Indexing || previous.RequestedByUserId is not Guid actor) return;
        var refresh = await db.ProcessingJobRefreshes.AsNoTracking().SingleOrDefaultAsync(item => item.JobId == previous.Id, token);
        var published = refresh?.AccessVersion is not null || refresh?.ContentHash is not null || refresh?.ExtractionKey is not null;
        if (published && (refresh is null || refresh.AccessVersion is null || refresh.ContentHash is null || refresh.ExtractionKey is null ||
                refresh.ContentHash != refresh.InputContentHash)) return;
        var expectedVersion = published ? refresh!.AccessVersion!.Value : previous.DocumentAccessVersion;
        var expectedHash = published ? refresh!.ContentHash! : previous.ContentHash;
        var expectedKey = published ? refresh!.ExtractionKey : previous.ExtractionKey;

        var document = await db.Documents.FromSqlInterpolated($"SELECT * FROM documents WHERE \"Id\" = {previous.DocumentId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (document is null || !document.IsEnabled || document.AccessVersion != expectedVersion ||
            document.ContentHash != expectedHash || document.ExtractionKey != expectedKey) return;
        if (!await db.Documents.AnyAsync(item => item.Id == document.Id && item.IsEnabled &&
            item.KnowledgeSources.Any(link => link.KnowledgeSourceId == previous.KnowledgeSourceId) &&
            db.KnowledgeSources.Any(source => source.Id == previous.KnowledgeSourceId && source.IsEnabled &&
                db.Users.Any(user => user.Id == actor && ManagerRoles.Contains(user.Role)) &&
                (source.Users.Any(access => access.UserId == actor) || source.Groups.Any(access =>
                    db.GroupMemberships.Any(member => member.GroupId == access.GroupId && member.UserId == actor)))), token)) return;
        if (await db.ProcessingJobs.AnyAsync(item => item.DocumentId == document.Id &&
                (item.Status == ProcessingJobState.Queued || item.Status == ProcessingJobState.Processing || item.Attempt > previous.Attempt), token)) return;
        if (await db.Database.SqlQuery<Guid>($"SELECT \"DocumentId\" AS \"Value\" FROM document_index_removals WHERE \"DocumentId\" = {document.Id}").AnyAsync(token) ||
            await db.Database.SqlQuery<Guid>($"SELECT \"DocumentId\" AS \"Value\" FROM document_source_deletions WHERE \"DocumentId\" = {document.Id} AND \"CompletedAtUtc\" IS NULL").AnyAsync(token)) return;

        var next = new ProcessingJob
        {
            DocumentId = document.Id, KnowledgeSourceId = previous.KnowledgeSourceId, RequestedByUserId = actor,
            PreviousJobId = previous.Id, Attempt = previous.Attempt + 1, ContentHash = expectedHash,
            ExtractionKey = expectedKey, DocumentAccessVersion = expectedVersion
        };
        db.ProcessingJobs.Add(next);
        if (refresh is not null) db.ProcessingJobRefreshes.Add(new ProcessingJobRefresh { JobId = next.Id, InputContentHash = refresh.InputContentHash });
        db.AuditEvents.Add(new AuditEvent
        {
            EntityType = "processing_job", EntityId = next.Id.ToString(), ActorUserId = null,
            Action = "processing_job.auto_retry_queued", RequestId = "recovery-" + Guid.NewGuid().ToString("N"),
            Changes = JsonSerializer.Serialize(new { PreviousJobId = previous.Id, next.DocumentId, next.Attempt })
        });
        await db.SaveChangesAsync(token);
    }
}
