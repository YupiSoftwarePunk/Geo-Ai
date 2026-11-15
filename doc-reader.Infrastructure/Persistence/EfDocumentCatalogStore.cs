using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Domain.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfDocumentCatalogStore(ChatDbContext database, doc_reader.Infrastructure.Configuration.BackendOptions? options = null) : IDocumentCatalogStore
{
    private static readonly string[] ReaderRoles = SystemRoles.All.Where(role => Permissions.Allows(role, Permissions.ReadAssignedDocuments)).ToArray();

    internal IQueryable<Document> Allowed(Guid userId)
    {
        var departments = database.UserDepartments.Where(item => item.UserId == userId).Select(item => item.DepartmentId);
        var ownDocuments = database.DocumentDepartments.Where(item => departments.Contains(item.DepartmentId)).Select(item => item.DocumentId);
        var ownSources = database.KnowledgeSourceDepartments.Where(item => departments.Contains(item.DepartmentId)).Select(item => item.KnowledgeSourceId);
        var sources = database.KnowledgeSources.Where(source => ownSources.Contains(source.Id) ||
            database.DepartmentSharedSources.Any(shared => shared.KnowledgeSourceId == source.Id)).Select(source => source.Id);
        return database.Documents.AsNoTracking().Where(document => document.IsEnabled &&
            database.Users.Any(user => user.Id == userId && ReaderRoles.Contains(user.Role) &&
                (user.Role != SystemRoles.DepartmentHead ||
                 ((ownDocuments.Contains(document.Id) || database.DepartmentSharedDocuments.Any(shared => shared.DocumentId == document.Id)) &&
                  (!document.KnowledgeSources.Any() || document.KnowledgeSources.Any(link => sources.Contains(link.KnowledgeSourceId)))))) &&
            (document.OwnerId == userId || document.Users.Any(access => access.UserId == userId) ||
             document.Groups.Any(access => database.GroupMemberships.Any(member => member.GroupId == access.GroupId && member.UserId == userId))));
    }

    public async Task<IReadOnlyList<Document>> ReadableAsync(Guid userId, CancellationToken token) =>
        await Allowed(userId).Include(document => document.Users).Include(document => document.Groups)
            .Include(document => document.KnowledgeSources).AsSplitQuery().OrderBy(document => document.Id).ToArrayAsync(token);

    public async Task<IReadOnlyList<Document>> ReadReferenceDocumentsAsync(Guid userId, IReadOnlyCollection<Guid> documentIds, CancellationToken token) =>
        await Allowed(userId).Where(document => documentIds.Contains(document.Id)).OrderBy(document => document.Id).ToArrayAsync(token);

    public async Task<IReadOnlyList<DocumentCatalogEntry>> ListReadableAsync(Guid userId, int offset, int limit, CancellationToken token) =>
        await WithJobsAsync(await Allowed(userId).OrderBy(document => document.Id).Skip(offset).Take(limit).ToArrayAsync(token), token);

    public async Task<DocumentCatalogEntry?> FindReadableAsync(Guid userId, Guid documentId, CancellationToken token)
    {
        var document = await Allowed(userId).SingleOrDefaultAsync(document => document.Id == documentId, token);
        return document is null ? null : (await WithJobsAsync([document], token)).Single();
    }

    public async Task<Document?> ReadSamplingSnapshotAsync(Guid userId, Guid documentId, int maxCharacters, CancellationToken token)
    {
        var bounded = database.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM documents WHERE "Id" = {documentId}
                AND char_length("SpreadsheetData"::text) <= {maxCharacters}
            """);
        var row = await Allowed(userId).Where(document => document.Id == documentId).Select(document => new
        {
            Oversized = document.SpreadsheetData != null && !bounded.Contains(document.Id),
            Document = new Document
            {
                Id = document.Id, RelativePath = document.RelativePath, ContentHash = document.ContentHash,
                AccessVersion = document.AccessVersion, ExtractionKey = document.ExtractionKey,
                SpreadsheetData = bounded.Contains(document.Id)
                    ? document.SpreadsheetData : null
            }
        }).SingleOrDefaultAsync(token);
        if (row?.Oversized == true || row?.Document.SpreadsheetData?.Length > maxCharacters) throw new DocumentTooLargeException();
        return row?.Document;
    }

    public async Task<byte[]?> ReadVersionBytesAsync(Guid documentId, string contentHash, CancellationToken token)
    {
        var limit = await database.Set<SystemSettings>().AsNoTracking().Select(value => value.MaxFileSizeBytes).SingleAsync(token);
        if (limit is null or <= 0) throw new FeatureNotConfiguredException();
        var sizes = await database.Database.SqlQuery<long>($"SELECT octet_length(\"Content\")::bigint AS \"Value\" FROM document_version_bytes WHERE \"DocumentId\" = {documentId} AND \"ContentHash\" = {contentHash}").ToArrayAsync(token);
        if (sizes.Length == 0) return null;
        if (limit.HasValue && sizes.Single() > limit.Value) throw new DocumentTooLargeException();
        // The blob may change between the size check and the read. Enforce the
        // same bound inside the query that actually transfers it to the client.
        var content = await database.Database.SqlQuery<byte[]>($"SELECT \"Content\" AS \"Value\" FROM document_version_bytes WHERE \"DocumentId\" = {documentId} AND \"ContentHash\" = {contentHash} AND octet_length(\"Content\") <= {limit.Value}").SingleOrDefaultAsync(token);
        if (limit.HasValue && content is not null && content.LongLength > limit.Value) throw new DocumentTooLargeException();
        return content;
    }

    public async Task<bool> PruneOneVersionArchiveAsync(CancellationToken token)
    {
        if (options?.DocumentVersionRetentionCount is not int keep) return false;
        if (keep <= 0) throw new InvalidOperationException("Invalid document version retention configuration.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var candidates = await database.Documents.FromSqlInterpolated($"SELECT d.* FROM documents AS d WHERE (SELECT count(*) FROM document_version_bytes AS v WHERE v.\"DocumentId\" = d.\"Id\") > {keep} ORDER BY d.\"Id\" LIMIT 1 FOR UPDATE OF d SKIP LOCKED").AsNoTracking().ToArrayAsync(token);
        var document = candidates.SingleOrDefault();
        if (document is null) { await transaction.CommitAsync(token); return false; }
        var currentExists = await database.Database.SqlQuery<string>($"SELECT \"ContentHash\" AS \"Value\" FROM document_version_bytes WHERE \"DocumentId\" = {document.Id} AND \"ContentHash\" = {document.ContentHash}").AnyAsync(token);
        var offset = keep - (currentExists ? 1 : 0);
        var removed = await database.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM document_version_bytes WHERE \"DocumentId\" = {document.Id} AND \"ContentHash\" IN (SELECT \"ContentHash\" FROM document_version_bytes WHERE \"DocumentId\" = {document.Id} AND \"ContentHash\" <> {document.ContentHash} ORDER BY \"CreatedAtUtc\" DESC, \"ContentHash\" OFFSET {offset})", token);
        if (removed > 0)
        {
            database.AuditEvents.Add(new AuditEvent
            {
                ActorUserId = null,
                Action = "document.versions_pruned",
                EntityId = document.Id.ToString(),
                RequestId = "retention-" + Guid.NewGuid().ToString("N"),
                Changes = JsonSerializer.Serialize(new { RemovedCount = removed, RetentionCount = keep })
            });
            await database.SaveChangesAsync(token);
        }
        await transaction.CommitAsync(token);
        return removed > 0;
    }

    private IQueryable<Guid> ManagedSourceIds(Guid actorId) => database.KnowledgeSources.Where(source =>
        source.Users.Any(access => access.UserId == actorId) || source.Groups.Any(access =>
            database.GroupMemberships.Any(member => member.UserId == actorId && member.GroupId == access.GroupId))).Select(source => source.Id);

    // Administrative metadata is not permission to read/download document contents.
    // A shared document exposes its ACL only when every current source is assigned to the knowledge manager.
    private IQueryable<Document> AdministrationScope(Guid actorId)
    {
        var sources = ManagedSourceIds(actorId);
        return database.Documents.AsNoTracking().Where(document => database.Users.Any(actor => actor.Id == actorId &&
            (actor.Role == SystemRoles.SystemAdmin || actor.Role == SystemRoles.KnowledgeAdmin && document.KnowledgeSources.Any() &&
                document.KnowledgeSources.All(link => sources.Contains(link.KnowledgeSourceId)))));
    }

    private async Task RequireAdministrationRoleAsync(Guid actorId, CancellationToken token)
    {
        if (!await database.Users.AnyAsync(actor => actor.Id == actorId &&
            (actor.Role == SystemRoles.SystemAdmin || actor.Role == SystemRoles.KnowledgeAdmin), token)) throw new ResourceAccessDeniedException();
    }

    public async Task<IReadOnlyList<DocumentCatalogEntry>> ListAdministrationAsync(Guid actorId, int offset, int limit, CancellationToken token)
    {
        await RequireAdministrationRoleAsync(actorId, token);
        var documents = await AdministrationScope(actorId).Include(document => document.Users).Include(document => document.Groups)
            .Include(document => document.KnowledgeSources).AsSplitQuery().OrderBy(document => document.Id).Skip(offset).Take(limit).ToArrayAsync(token);
        return await AdministrationEntriesAsync(actorId, documents, token);
    }

    public async Task<DocumentCatalogEntry?> FindAdministrationAsync(Guid actorId, Guid documentId, CancellationToken token)
    {
        await RequireAdministrationRoleAsync(actorId, token);
        var document = await AdministrationScope(actorId).Include(document => document.Users).Include(document => document.Groups)
            .Include(document => document.KnowledgeSources).AsSplitQuery().SingleOrDefaultAsync(document => document.Id == documentId, token);
        return document is null ? null : (await AdministrationEntriesAsync(actorId, [document], token)).SingleOrDefault();
    }

    private async Task<IReadOnlyList<DocumentCatalogEntry>> AdministrationEntriesAsync(Guid actorId, Document[] documents, CancellationToken token)
    {
        var sources = ManagedSourceIds(actorId);
        var jobs = database.ProcessingJobs.Where(job => database.Users.Any(actor => actor.Id == actorId &&
            (actor.Role == SystemRoles.SystemAdmin || actor.Role == SystemRoles.KnowledgeAdmin &&
                sources.Contains(job.KnowledgeSourceId) && database.DocumentKnowledgeSources.Any(link =>
                    link.DocumentId == job.DocumentId && link.KnowledgeSourceId == job.KnowledgeSourceId))));
        var entries = await WithJobsAsync(documents, token, jobs);
        await RequireAdministrationRoleAsync(actorId, token);
        var ids = documents.Select(document => document.Id).ToArray();
        var current = await AdministrationScope(actorId).Where(document => ids.Contains(document.Id))
            .ToDictionaryAsync(document => document.Id, document => document.AccessVersion, token);
        return entries.Where(entry => current.TryGetValue(entry.Document.Id, out var version) && version == entry.Document.AccessVersion).ToArray();
    }

    private async Task<IReadOnlyList<DocumentCatalogEntry>> WithJobsAsync(Document[] documents, CancellationToken token, IQueryable<ProcessingJob>? jobScope = null)
    {
        if (documents.Length == 0) return [];
        var ids = documents.Select(document => document.Id).ToArray();
        // One query for the page; never load claim credentials or document text into the public projection.
        var jobs = await (jobScope ?? database.ProcessingJobs).AsNoTracking().Where(job => ids.Contains(job.DocumentId))
            .GroupBy(job => job.DocumentId).Select(group => group.OrderByDescending(job => job.CreatedAtUtc).ThenByDescending(job => job.Id)
                .Select(job => new ProcessingJob { Id = job.Id, DocumentId = job.DocumentId, Status = job.Status, Warnings = job.Warnings, Failure = job.Failure }).First())
            .ToDictionaryAsync(job => job.DocumentId, token);
        return documents.Select(document => new DocumentCatalogEntry(document, jobs.GetValueOrDefault(document.Id))).ToArray();
    }

    public async Task EnsureReadableAsync(Guid userId, IReadOnlyCollection<Guid> documentIds, CancellationToken token)
    {
        if (documentIds.Count == 0) return;
        var ids = documentIds.Distinct().ToArray();
        if (await Allowed(userId).CountAsync(document => ids.Contains(document.Id), token) != ids.Length)
            throw new ResourceAccessDeniedException();
    }

    public async Task ValidateAsync(Guid userId, IReadOnlyList<SourceDocument> documents, CancellationToken token)
    {
        var ids = documents.Select(document => document.DocumentId ?? Guid.Empty).Distinct().ToArray();
        var current = await Allowed(userId).Where(document => ids.Contains(document.Id)).ToDictionaryAsync(document => document.Id, token);
        if (documents.Any(document => document.RequestedByUserId != userId || document.DocumentId is null ||
            !current.TryGetValue(document.DocumentId.Value, out var row) || row.RelativePath != document.Source || row.ContentHash != document.ContentHash || row.AccessVersion != document.AccessVersion ||
            document.RequireExtractionKey && row.ExtractionKey != document.ExtractionKey))
            throw new ResourceAccessDeniedException();
    }

    public Task<bool> IsSystemAdministratorAsync(Guid userId, CancellationToken token) =>
        database.Users.AnyAsync(user => user.Id == userId && user.Role == SystemRoles.SystemAdmin, token);

    public async Task RegisterAsync(Guid actorId, Document document, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeWriterAsync(actorId, token);
        // Serialize registration with concurrent inserts/refreshes before classifying a duplicate path.
        await database.Database.ExecuteSqlRawAsync("LOCK TABLE documents IN SHARE ROW EXCLUSIVE MODE", token);
        var existing = await database.Documents.AsNoTracking().SingleOrDefaultAsync(row => row.RelativePath == document.RelativePath, token);
        if (existing is not null) throw new DocumentRegistrationConflictException(existing.ContentHash != document.ContentHash);
        document.Users = users.Distinct().Select(id => new DocumentUserAccess { UserId = id }).ToList();
        document.Groups = groups.Distinct().Select(id => new DocumentGroupAccess { GroupId = id }).ToList();
        AssignFragmentIds(document);
        database.Documents.Add(document);
        AddAudit(actorId, document.Id, "document.registered", requestId, new
        {
            document.OwnerId,
            document.VersionFamilyId,
            Users = users,
            Groups = groups,
            SourceIds = document.KnowledgeSources.Select(source => source.KnowledgeSourceId).Order().ToArray()
        });
        await database.SaveChangesAsync(token);
        await SaveVersionBytesAsync(actorId, document.Id, document.ContentHash, document.OriginalBytes, requestId, token);
        await transaction.CommitAsync(token);
    }

    public async Task SetVersionFamilyAsync(Guid actorId, Guid documentId, Guid? familyId, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || documentId == Guid.Empty || familyId == Guid.Empty || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid document version family.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeWriterAsync(actorId, token);
        var document = await LockDocumentAsync(documentId, token);
        if (document.VersionFamilyId != familyId)
        {
            var oldFamilyId = document.VersionFamilyId;
            document.VersionFamilyId = familyId;
            document.AccessVersion = checked(document.AccessVersion + 1);
            AddAudit(actorId, documentId, "document.version_family_changed", requestId, new { OldFamilyId = oldFamilyId, FamilyId = familyId });
            await database.SaveChangesAsync(token);
        }
        await transaction.CommitAsync(token);
    }

    public async Task ReplaceAccessAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null)
    {
        expectedAccess?.Validate();
        if (actorId == Guid.Empty || documentId == Guid.Empty || users is null || groups is null ||
            users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid document assignment.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeWriterAsync(actorId, token);
        var document = await LockDocumentAsync(documentId, token);
        var oldUsers = await database.DocumentUserAccess.Where(access => access.DocumentId == documentId).Select(access => access.UserId).ToArrayAsync(token);
        var oldGroups = await database.DocumentGroupAccess.Where(access => access.DocumentId == documentId).Select(access => access.GroupId).ToArrayAsync(token);
        if (new AccessAssignmentState(users.ToArray(), groups.ToArray()).Matches(oldUsers, oldGroups))
        {
            await transaction.CommitAsync(token);
            return;
        }
        if (expectedAccess is not null && !expectedAccess.Matches(oldUsers, oldGroups))
            throw new AccessStateConflictException();
        await database.DocumentUserAccess.Where(access => access.DocumentId == documentId).ExecuteDeleteAsync(token);
        await database.DocumentGroupAccess.Where(access => access.DocumentId == documentId).ExecuteDeleteAsync(token);
        foreach (var entry in database.ChangeTracker.Entries<DocumentUserAccess>().Where(entry => entry.Entity.DocumentId == documentId).ToArray()) entry.State = EntityState.Detached;
        foreach (var entry in database.ChangeTracker.Entries<DocumentGroupAccess>().Where(entry => entry.Entity.DocumentId == documentId).ToArray()) entry.State = EntityState.Detached;
        document.Users.Clear(); document.Groups.Clear();
        database.DocumentUserAccess.AddRange(users.Distinct().Select(id => new DocumentUserAccess { DocumentId = documentId, UserId = id }));
        database.DocumentGroupAccess.AddRange(groups.Distinct().Select(id => new DocumentGroupAccess { DocumentId = documentId, GroupId = id }));
        document.AccessVersion = checked(document.AccessVersion + 1);
        AddAudit(actorId, documentId, "document.access_replaced", requestId, new { OldUsers = oldUsers, OldGroups = oldGroups, Users = users, Groups = groups });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task SetEnabledAsync(Guid actorId, Guid documentId, bool enabled, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || documentId == Guid.Empty || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid document state change.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var document = await DocumentWriteAuthorization.RequireManagerAsync(database, actorId, documentId, token);
        if (enabled && await database.Database.SqlQuery<Guid>($"SELECT \"DocumentId\" AS \"Value\" FROM document_source_deletions WHERE \"DocumentId\" = {documentId}").AnyAsync(token))
            throw new ProcessingJobConflictException();
        // PUT of the current state is a no-op: no redundant audit or invalidation of saved references/jobs.
        if (document.IsEnabled == enabled) { await transaction.CommitAsync(token); return; }
        document.IsEnabled = enabled;
        document.AccessVersion = checked(document.AccessVersion + 1);
        AddAudit(actorId, documentId, enabled ? "document.enabled" : "document.disabled", requestId, new { IsEnabled = enabled });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private async Task AuthorizeWriterAsync(Guid actorId, CancellationToken token)
    {
        var actor = await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE \"Id\" = {actorId} FOR SHARE").AsNoTracking().SingleOrDefaultAsync(token);
        if (actor?.Role != SystemRoles.SystemAdmin) throw new ResourceAccessDeniedException();
    }

    private async Task<Document> LockDocumentAsync(Guid documentId, CancellationToken token) =>
        await database.Documents.FromSqlInterpolated($"SELECT * FROM documents WHERE \"Id\" = {documentId} FOR UPDATE").SingleOrDefaultAsync(token)
        ?? throw new KeyNotFoundException("Document not found.");

    public async Task<Document> GetForAdministrationAsync(Guid actorId, Guid documentId, CancellationToken token)
    {
        if (!await IsSystemAdministratorAsync(actorId, token)) throw new ResourceAccessDeniedException();
        return await database.Documents.AsNoTracking().SingleOrDefaultAsync(document => document.Id == documentId, token) ?? throw new ResourceAccessDeniedException();
    }

    public async Task RefreshAsync(Guid actorId, Guid documentId, DocumentContentSnapshot content, string requestId, CancellationToken token)
    {
        await using var transaction = database.Database.CurrentTransaction is null ? await database.Database.BeginTransactionAsync(token) : null;
        var document = await DocumentWriteAuthorization.RequireManagerAsync(database, actorId, documentId, token);
        if (await database.Database.SqlQuery<Guid>($"SELECT \"DocumentId\" AS \"Value\" FROM document_source_deletions WHERE \"DocumentId\" = {documentId}").AnyAsync(token))
            throw new ProcessingJobConflictException();
        await SaveVersionBytesAsync(actorId, documentId, content.ContentHash, content.OriginalBytes, requestId, token);
        // Keep the access version and indexed point IDs when the complete persisted
        // extraction snapshot is unchanged. Authorization and the row lock are still
        // required, and the worker will still upsert and clean obsolete index points.
        if (await SnapshotMatchesAsync(document, content, token))
        {
            if (transaction is not null) await transaction.CommitAsync(token);
            return;
        }
        await database.DocumentFragments.Where(fragment => fragment.DocumentId == documentId).ExecuteDeleteAsync(token);
        foreach (var entry in database.ChangeTracker.Entries<DocumentFragment>().Where(entry => entry.Entity.DocumentId == documentId).ToArray()) entry.State = EntityState.Detached;
        document.Fragments.Clear();
        content.ApplyTo(document);
        AssignFragmentIds(document);
        database.DocumentFragments.AddRange(document.Fragments);
        document.AccessVersion = checked(document.AccessVersion + 1);
        AddAudit(actorId, documentId, "document.content_refreshed", requestId, new { document.AccessVersion });
        await database.SaveChangesAsync(token);
        if (transaction is not null) await transaction.CommitAsync(token);
    }

    private async Task<bool> SnapshotMatchesAsync(Document document, DocumentContentSnapshot content, CancellationToken token)
    {
        if (content.Fragments.Count == 0 || document.ContentHash != content.ContentHash || document.ExtractionKey != content.ExtractionKey ||
            document.FileName != content.FileName || document.MediaType != content.MediaType || document.SizeBytes != content.SizeBytes ||
            document.ModifiedAtUtc?.Ticks / 10 != content.ModifiedAtUtc.Ticks / 10 || document.SpreadsheetData != content.SpreadsheetData ||
            JsonSerializer.Serialize(document.Extraction) != JsonSerializer.Serialize(content.Extraction)) return false;

        var stored = await database.DocumentFragments.AsNoTracking().Where(fragment => fragment.DocumentId == document.Id)
            .OrderBy(fragment => fragment.Ordinal).ToArrayAsync(token);
        if (stored.Length != content.Fragments.Count) return false;
        for (var i = 0; i < stored.Length; i++)
        {
            var existing = stored[i]; var incoming = content.Fragments[i];
            if (existing.Id == Guid.Empty || existing.Ordinal != i || existing.ContentHash != content.ContentHash ||
                existing.ExtractionKey != content.ExtractionKey || existing.Text != incoming.Text || existing.Page != incoming.Page ||
                existing.Section != incoming.Section || JsonSerializer.Serialize(existing.Origin) != JsonSerializer.Serialize(incoming.Origin)) return false;
        }
        return true;
    }

    private async Task SaveVersionBytesAsync(Guid actorId, Guid documentId, string hash, byte[]? bytes, string requestId, CancellationToken token)
    {
        // Legacy/test extractors may not provide source bytes. Never fabricate an archive.
        if (bytes is null) return;
        if (!string.Equals(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), hash, StringComparison.Ordinal))
            throw new DocumentFileChangedException();
        await database.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO document_version_bytes (\"DocumentId\", \"ContentHash\", \"Content\") VALUES ({documentId}, {hash}, {bytes}) ON CONFLICT (\"DocumentId\", \"ContentHash\") DO NOTHING", token);
        if (options?.DocumentVersionRetentionCount is int keep)
        {
            if (keep <= 0) throw new InvalidOperationException("Invalid document version retention configuration.");
            var removed = await database.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM document_version_bytes WHERE \"DocumentId\" = {documentId} AND \"ContentHash\" IN (SELECT \"ContentHash\" FROM document_version_bytes WHERE \"DocumentId\" = {documentId} AND \"ContentHash\" <> {hash} ORDER BY \"CreatedAtUtc\" DESC, \"ContentHash\" OFFSET {keep - 1})", token);
            if (removed > 0)
            {
                AddAudit(actorId, documentId, "document.versions_pruned", requestId, new { RemovedCount = removed, RetentionCount = keep });
                await database.SaveChangesAsync(token);
            }
        }
    }

    public async Task<DocumentCatalogEntry> ReplaceSourcesAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> sourceIds, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || documentId == Guid.Empty || sourceIds is null || sourceIds.Any(id => id == Guid.Empty) ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64) throw new ArgumentException("Invalid document sources.");
        var requested = sourceIds.Distinct().Order().ToArray();
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeWriterAsync(actorId, token);
        var document = await LockDocumentAsync(documentId, token);
        await database.Entry(document).ReloadAsync(token);
        var previous = await database.DocumentKnowledgeSources.Where(source => source.DocumentId == documentId)
            .OrderBy(source => source.KnowledgeSourceId).Select(source => source.KnowledgeSourceId).ToArrayAsync(token);
        if (!previous.SequenceEqual(requested))
        {
            await database.DocumentKnowledgeSources.Where(source => source.DocumentId == documentId).ExecuteDeleteAsync(token);
            foreach (var entry in database.ChangeTracker.Entries<DocumentKnowledgeSource>().Where(entry => entry.Entity.DocumentId == documentId).ToArray()) entry.State = EntityState.Detached;
            document.KnowledgeSources.Clear();
            database.DocumentKnowledgeSources.AddRange(requested.Select(id => new DocumentKnowledgeSource { DocumentId = documentId, KnowledgeSourceId = id }));
            document.AccessVersion = checked(document.AccessVersion + 1);
            AddAudit(actorId, documentId, "document.sources_replaced", requestId, new { OldSourceIds = previous, SourceIds = requested });
            await database.SaveChangesAsync(token);
        }
        // Capture the acknowledged state under the same document/role locks, including a no-op PUT.
        var result = await FindAdministrationAsync(actorId, documentId, token) ?? throw new ResourceAccessDeniedException();
        await transaction.CommitAsync(token);
        return result;
    }

    public async Task<IReadOnlyList<DocumentFragment>> ReadFragmentsAsync(Guid userId, Guid documentId, CancellationToken token)
    {
        if (!await Allowed(userId).AnyAsync(document => document.Id == documentId, token)) throw new ResourceAccessDeniedException();
        return await (from document in Allowed(userId)
                      join fragment in database.DocumentFragments.AsNoTracking() on document.Id equals fragment.DocumentId
                      where document.Id == documentId && document.ContentHash == fragment.ContentHash && document.ExtractionKey == fragment.ExtractionKey
                      orderby fragment.Ordinal
                      select fragment).ToArrayAsync(token);
    }

    public async Task<IReadOnlyList<DocumentFragment>> ReadFragmentsBoundedAsync(Guid userId, Guid documentId, int maxFragments,
        int maxCharacters, CancellationToken token)
    {
        var query = from document in Allowed(userId)
                    join fragment in database.DocumentFragments.AsNoTracking() on document.Id equals fragment.DocumentId
                    where document.Id == documentId && document.ContentHash == fragment.ContentHash && document.ExtractionKey == fragment.ExtractionKey
                    orderby fragment.Ordinal
                    select new
                    {
                        fragment.Id, fragment.Ordinal, fragment.Page, fragment.Section, fragment.Origin,
                        Text = fragment.Text.Length <= maxCharacters ? fragment.Text : null
                    };
        var result = new List<DocumentFragment>();
        var remaining = maxCharacters;
        await foreach (var row in query.AsAsyncEnumerable().WithCancellation(token))
        {
            if (result.Count >= maxFragments || row.Text is null || row.Text.Length > remaining)
                throw new ArgumentException("Geological draft input exceeds configured limits.");
            remaining -= row.Text.Length;
            result.Add(new() { Id = row.Id, Ordinal = row.Ordinal, Text = row.Text, Page = row.Page, Section = row.Section, Origin = row.Origin });
        }
        return result;
    }

    private static void AssignFragmentIds(Document document)
    {
        foreach (var fragment in document.Fragments)
            fragment.Id = DocumentFragment.CreateId(document.Id, fragment.ExtractionKey, fragment.Ordinal);
    }

    public async Task SetOwnerAsync(Guid actorId, Guid documentId, Guid ownerId, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeWriterAsync(actorId, token);
        var document = await LockDocumentAsync(documentId, token);
        var previous = document.OwnerId;
        document.OwnerId = ownerId;
        document.AccessVersion = checked(document.AccessVersion + 1);
        AddAudit(actorId, documentId, "document.owner_changed", requestId, new { OldOwnerId = previous, OwnerId = ownerId });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private void AddAudit(Guid actorId, Guid documentId, string action, string requestId, object changes) => database.AuditEvents.Add(new AuditEvent
    {
        ActorUserId = actorId,
        Action = action,
        EntityId = documentId.ToString(),
        RequestId = requestId,
        Changes = JsonSerializer.Serialize(changes)
    });
}
