using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Domain.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfDocumentCatalogStore(ChatDbContext database) : IDocumentCatalogStore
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
        await Allowed(userId).OrderBy(document => document.Id).ToArrayAsync(token);

    public async Task<IReadOnlyList<Document>> ReadReferenceDocumentsAsync(Guid userId, IReadOnlyCollection<Guid> documentIds, CancellationToken token) =>
        await Allowed(userId).Where(document => documentIds.Contains(document.Id)).OrderBy(document => document.Id).ToArrayAsync(token);

    public async Task<IReadOnlyList<DocumentCatalogEntry>> ListReadableAsync(Guid userId, int offset, int limit, CancellationToken token) =>
        await WithJobsAsync(await Allowed(userId).OrderBy(document => document.Id).Skip(offset).Take(limit).ToArrayAsync(token), token);

    public async Task<DocumentCatalogEntry?> FindReadableAsync(Guid userId, Guid documentId, CancellationToken token)
    {
        var document = await Allowed(userId).SingleOrDefaultAsync(document => document.Id == documentId, token);
        return document is null ? null : (await WithJobsAsync([document], token)).Single();
    }

    private async Task<IReadOnlyList<DocumentCatalogEntry>> WithJobsAsync(Document[] documents, CancellationToken token)
    {
        if (documents.Length == 0) return [];
        var ids = documents.Select(document => document.Id).ToArray();
        // One query for the page; never load claim credentials or document text into the public projection.
        var jobs = await database.ProcessingJobs.AsNoTracking().Where(job => ids.Contains(job.DocumentId))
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
            !current.TryGetValue(document.DocumentId.Value, out var row) || row.RelativePath != document.Source || row.ContentHash != document.ContentHash || row.AccessVersion != document.AccessVersion))
            throw new ResourceAccessDeniedException();
    }

    public Task<bool> IsSystemAdministratorAsync(Guid userId, CancellationToken token) =>
        database.Users.AnyAsync(user => user.Id == userId && user.Role == SystemRoles.SystemAdmin, token);

    public async Task RegisterAsync(Guid actorId, Document document, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeWriterAsync(actorId, token);
        document.Users = users.Distinct().Select(id => new DocumentUserAccess { UserId = id }).ToList();
        document.Groups = groups.Distinct().Select(id => new DocumentGroupAccess { GroupId = id }).ToList();
        AssignFragmentIds(document);
        database.Documents.Add(document);
        AddAudit(actorId, document.Id, "document.registered", requestId, new
        {
            document.OwnerId,
            Users = users,
            Groups = groups,
            SourceIds = document.KnowledgeSources.Select(source => source.KnowledgeSourceId).Order().ToArray()
        });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task ReplaceAccessAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || documentId == Guid.Empty || users is null || groups is null ||
            users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid document assignment.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeWriterAsync(actorId, token);
        var document = await LockDocumentAsync(documentId, token);
        var oldUsers = await database.DocumentUserAccess.Where(access => access.DocumentId == documentId).Select(access => access.UserId).ToArrayAsync(token);
        var oldGroups = await database.DocumentGroupAccess.Where(access => access.DocumentId == documentId).Select(access => access.GroupId).ToArrayAsync(token);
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
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeWriterAsync(actorId, token);
        var document = await LockDocumentAsync(documentId, token);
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
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeWriterAsync(actorId, token);
        var document = await LockDocumentAsync(documentId, token);
        await database.DocumentFragments.Where(fragment => fragment.DocumentId == documentId).ExecuteDeleteAsync(token);
        foreach (var entry in database.ChangeTracker.Entries<DocumentFragment>().Where(entry => entry.Entity.DocumentId == documentId).ToArray()) entry.State = EntityState.Detached;
        document.Fragments.Clear();
        content.ApplyTo(document);
        AssignFragmentIds(document);
        database.DocumentFragments.AddRange(document.Fragments);
        document.AccessVersion = checked(document.AccessVersion + 1);
        AddAudit(actorId, documentId, "document.content_refreshed", requestId, new { document.AccessVersion });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task ReplaceSourcesAsync(Guid actorId, Guid documentId, IReadOnlyCollection<Guid> sourceIds, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeWriterAsync(actorId, token);
        var document = await LockDocumentAsync(documentId, token);
        var previous = await database.DocumentKnowledgeSources.Where(source => source.DocumentId == documentId).Select(source => source.KnowledgeSourceId).ToArrayAsync(token);
        await database.DocumentKnowledgeSources.Where(source => source.DocumentId == documentId).ExecuteDeleteAsync(token);
        foreach (var entry in database.ChangeTracker.Entries<DocumentKnowledgeSource>().Where(entry => entry.Entity.DocumentId == documentId).ToArray()) entry.State = EntityState.Detached;
        document.KnowledgeSources.Clear();
        database.DocumentKnowledgeSources.AddRange(sourceIds.Distinct().Select(id => new DocumentKnowledgeSource { DocumentId = documentId, KnowledgeSourceId = id }));
        document.AccessVersion = checked(document.AccessVersion + 1);
        AddAudit(actorId, documentId, "document.sources_replaced", requestId, new { OldSourceIds = previous, SourceIds = sourceIds });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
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

    private static void AssignFragmentIds(Document document)
    {
        foreach (var fragment in document.Fragments)
            fragment.Id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(document.Id + "\0" + fragment.ExtractionKey + "\0" + fragment.Ordinal))[..16]);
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
