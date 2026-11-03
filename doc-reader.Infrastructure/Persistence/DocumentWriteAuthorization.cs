using doc_reader.Application.Exceptions;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;
namespace doc_reader.Infrastructure.Persistence;

internal static class DocumentWriteAuthorization
{
    public static async Task<Document> RequireManagerAsync(ChatDbContext database, Guid actorId, Guid documentId, CancellationToken token)
    {
        var actor = await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE \"Id\" = {actorId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (actor?.Role is not (SystemRoles.SystemAdmin or SystemRoles.KnowledgeAdmin)) throw new ResourceAccessDeniedException();
        Guid[] groups = [], lockedSources = [];
        if (actor.Role == SystemRoles.KnowledgeAdmin)
        {
            groups = await database.Groups.FromSqlInterpolated($"""
                SELECT * FROM groups WHERE "Id" IN (SELECT "GroupId" FROM group_memberships WHERE "UserId" = {actorId})
                ORDER BY "Id" FOR SHARE
                """).AsNoTracking().Select(group => group.Id).ToArrayAsync(token);
            var ids = await database.DocumentKnowledgeSources.Where(link => link.DocumentId == documentId).Select(link => link.KnowledgeSourceId).ToArrayAsync(token);
            lockedSources = await database.KnowledgeSources.FromSqlInterpolated($"SELECT * FROM knowledge_sources WHERE \"Id\" = ANY({ids}) ORDER BY \"Id\" FOR SHARE")
                .AsNoTracking().Select(source => source.Id).ToArrayAsync(token);
        }
        var document = await database.Documents.FromSqlInterpolated($"SELECT * FROM documents WHERE \"Id\" = {documentId} FOR UPDATE")
            .SingleOrDefaultAsync(token) ?? throw new KeyNotFoundException("Document not found.");
        await database.Entry(document).ReloadAsync(token);
        if (actor.Role == SystemRoles.KnowledgeAdmin)
        {
            var current = await database.DocumentKnowledgeSources.Where(link => link.DocumentId == documentId).Select(link => link.KnowledgeSourceId).ToArrayAsync(token);
            var assigned = await database.KnowledgeSources.Where(source => current.Contains(source.Id) &&
                (source.Users.Any(access => access.UserId == actorId) || source.Groups.Any(access => groups.Contains(access.GroupId) &&
                    database.GroupMemberships.Any(member => member.GroupId == access.GroupId && member.UserId == actorId))))
                .Select(source => source.Id).ToArrayAsync(token);
            if (current.Length == 0 || current.Except(lockedSources).Any() || current.Except(assigned).Any()) throw new ResourceAccessDeniedException();
        }
        return document;
    }
}
