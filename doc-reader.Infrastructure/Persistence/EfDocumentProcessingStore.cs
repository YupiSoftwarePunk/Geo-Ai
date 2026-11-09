using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;
namespace doc_reader.Infrastructure.Persistence;

public sealed class EfDocumentProcessingStore(ChatDbContext database, IDocumentCatalogStore documents, IProcessingJobStore jobs) : IDocumentProcessingStore
{
    public async Task<ProcessingJob> RefreshAsync(Guid actorId, Guid documentId, Guid? sourceId, long version, DocumentContentSnapshot content, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var document = await DocumentWriteAuthorization.RequireManagerAsync(database, actorId, documentId, token);
        if (document.AccessVersion != version) throw new DocumentFileChangedException();
        await documents.RefreshAsync(actorId, documentId, content, requestId, token);
        var job = await jobs.EnqueueAsync(actorId, documentId, sourceId, null, requestId, token);
        await transaction.CommitAsync(token);
        return job;
    }

    public async Task<SourceDocument> BeginRemovalAsync(Guid actorId, Guid documentId, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var document = await DocumentWriteAuthorization.RequireManagerAsync(database, actorId, documentId, token);
        document.AccessVersion = checked(document.AccessVersion + 1);
        Audit(actorId, document, "document.index_removal_requested", requestId);
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
        return new(document.RelativePath, "", document.Id, document.ContentHash, document.AccessVersion, actorId);
    }

    public async Task ValidateRemovalAsync(Guid actorId, SourceDocument document, CancellationToken token)
    {
        var entry = await documents.FindAdministrationAsync(actorId, document.DocumentId!.Value, token) ?? throw new ResourceAccessDeniedException();
        if (entry.Document.AccessVersion != document.AccessVersion) throw new DocumentFileChangedException();
    }

    public async Task FinishRemovalAsync(Guid actorId, SourceDocument snapshot, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var document = await DocumentWriteAuthorization.RequireManagerAsync(database, actorId, snapshot.DocumentId!.Value, token);
        if (document.AccessVersion != snapshot.AccessVersion) throw new DocumentFileChangedException();
        Audit(actorId, document, "document.index_removed", requestId);
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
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
        if (document.AccessVersion != job.DocumentAccessVersion || document.ContentHash != claim.ContentHash || document.ExtractionKey != claim.ExtractionKey)
            throw new DocumentFileChangedException();
        return (job, document);
    }

    public async Task ValidateWorkAsync(ProcessingJobClaim claim, CancellationToken token) { await ReadClaim(claim, token); }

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
            fragment.ContentHash == claim.ContentHash && fragment.ExtractionKey == claim.ExtractionKey)
            .OrderBy(fragment => fragment.Ordinal)
            .Select(fragment => new SourceFragment(fragment.Text, fragment.Ordinal, fragment.Id, fragment.Page, fragment.Section, fragment.Origin)).ToArrayAsync(token);
        if (fragments.Length == 0) throw new DocumentFileChangedException();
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
            job.Finish(ProcessingFailure.ProcessingFailed, [], null, DateTime.UtcNow);
            database.AuditEvents.Add(new AuditEvent
            {
                EntityType = "processing_job",
                EntityId = job.Id.ToString(),
                Action = "processing_job.failed",
                RequestId = "expired-" + Guid.NewGuid().ToString("N"),
                Changes = JsonSerializer.Serialize(new { Failure = "ProcessingFailed" })
            });
        }
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
    }

    private void Audit(Guid actorId, Document document, string action, string requestId) => database.AuditEvents.Add(new AuditEvent
    { ActorUserId = actorId, EntityId = document.Id.ToString(), Action = action, RequestId = requestId, Changes = JsonSerializer.Serialize(new { document.AccessVersion }) });
}
