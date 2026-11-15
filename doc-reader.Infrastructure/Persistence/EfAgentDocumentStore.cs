using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfAgentDocumentStore(ChatDbContext database) : IAgentDocumentStore
{
    private IQueryable<Document> Allowed(Guid userId, Guid versionId) => new EfDocumentCatalogStore(database).Allowed(userId)
        .Where(document => document.KnowledgeSources.Any(link =>
            database.KnowledgeSources.Any(source => source.Id == link.KnowledgeSourceId && source.IsEnabled) &&
            database.Set<AgentVersionKnowledgeSource>().Any(selected => selected.AgentVersionId == versionId && selected.KnowledgeSourceId == link.KnowledgeSourceId) &&
            database.Users.Any(user => user.Id == userId && (user.Role != SystemRoles.DepartmentHead ||
                database.DepartmentSharedSources.Any(shared => shared.KnowledgeSourceId == link.KnowledgeSourceId) ||
                database.KnowledgeSourceDepartments.Any(scope => scope.KnowledgeSourceId == link.KnowledgeSourceId &&
                    database.UserDepartments.Any(member => member.UserId == userId && member.DepartmentId == scope.DepartmentId))))));
    public async Task<IReadOnlyList<Document>> ReadableAsync(Guid userId, Guid versionId, CancellationToken token) =>
        await Allowed(userId, versionId).Include(document => document.Users).Include(document => document.Groups)
            .Include(document => document.KnowledgeSources).AsSplitQuery().OrderBy(document => document.Id).ToArrayAsync(token);
    public async Task<IReadOnlyList<Document>> ReadSelectedAsync(Guid userId, Guid versionId, IReadOnlyCollection<Guid> ids, CancellationToken token) =>
        await Allowed(userId, versionId).Where(document => ids.Contains(document.Id)).OrderBy(document => document.Id)
            .Select(document => new Document
            {
                Id = document.Id, RelativePath = document.RelativePath, ContentHash = document.ContentHash,
                ExtractionKey = document.ExtractionKey, AccessVersion = document.AccessVersion,
                ModifiedAtUtc = document.ModifiedAtUtc, VersionFamilyId = document.VersionFamilyId
            }).ToArrayAsync(token);
    public async Task EnsureReadableAsync(Guid userId, Guid versionId, IReadOnlyCollection<Guid> ids, CancellationToken token)
    {
        var unique = ids.Distinct().ToArray();
        if (unique.Length > 0 && await Allowed(userId, versionId).CountAsync(document => unique.Contains(document.Id), token) != unique.Length) throw new ResourceAccessDeniedException();
    }
    public async Task ValidateAsync(Guid userId, Guid versionId, IReadOnlyList<SourceDocument> documents, CancellationToken token)
    {
        await new EfDocumentCatalogStore(database).ValidateAsync(userId, documents, token);
        await EnsureReadableAsync(userId, versionId, documents.Select(document => document.DocumentId ?? Guid.Empty).ToArray(), token);
    }
}
