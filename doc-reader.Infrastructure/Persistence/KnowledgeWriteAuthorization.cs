using doc_reader.Application.Authorization;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

internal static class KnowledgeWriteAuthorization
{
    // Call inside the write transaction. Hold role, relevant memberships and source ACL until commit.
    public static async Task<KnowledgeSource> RequireManagerAsync(ChatDbContext database, Guid actorId, Guid sourceId, CancellationToken token, bool exclusive = true)
    {
        var actor = await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE \"Id\" = {actorId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (!Permissions.Allows(actor?.Role, Permissions.ManageAssignedKnowledge)) throw new ResourceAccessDeniedException();
        var groups = await database.Groups.FromSqlInterpolated($"""
            SELECT * FROM groups WHERE "Id" IN
                (SELECT "GroupId" FROM group_memberships WHERE "UserId" = {actorId})
            ORDER BY "Id" FOR SHARE
            """).AsNoTracking().Select(group => group.Id).ToArrayAsync(token);
        var source = await (exclusive
            ? database.KnowledgeSources.FromSqlInterpolated($"SELECT * FROM knowledge_sources WHERE \"Id\" = {sourceId} FOR UPDATE")
            : database.KnowledgeSources.FromSqlInterpolated($"SELECT * FROM knowledge_sources WHERE \"Id\" = {sourceId} FOR SHARE"))
            .AsNoTracking().SingleOrDefaultAsync(token) ?? throw new ResourceAccessDeniedException();
        // Ignore memberships acquired after the locked snapshot. They can authorize the next command.
        if (!await database.KnowledgeSourceUserAccess.AnyAsync(access => access.KnowledgeSourceId == sourceId && access.UserId == actorId, token) &&
            !await database.KnowledgeSourceGroupAccess.AnyAsync(access => access.KnowledgeSourceId == sourceId && groups.Contains(access.GroupId) &&
                database.GroupMemberships.Any(member => member.GroupId == access.GroupId && member.UserId == actorId), token))
            throw new ResourceAccessDeniedException();
        return source;
    }
}
