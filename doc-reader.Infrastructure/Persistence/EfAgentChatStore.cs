using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfAgentChatStore(ChatDbContext database) : IAgentChatStore
{
    private static readonly string[] UserRoles = SystemRoles.All.Where(role => Permissions.Allows(role, Permissions.UseAssignedAgents)).ToArray();

    public async Task<Chat?> CreateAsync(Guid ownerId, Guid agentId, string title, CancellationToken token)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        // A single statement uses one MVCC snapshot for role, live assignments and latest version.
        // Filtering Status after selecting the latest number prevents fallback to an older active version.
        var created = await database.Chats.FromSqlInterpolated($"""
            INSERT INTO chats ("Id", "UserId", "Title", "CreatedAtUtc", "UpdatedAtUtc", "AgentId", "AgentVersionId")
            SELECT {id}, {ownerId}, {title}, {now}, {now}, version."AgentId", version."Id"
            FROM agent_versions AS version
            WHERE version."AgentId" = {agentId} AND version."Status" = 'Active'
              AND NOT EXISTS (SELECT 1 FROM agent_versions newer WHERE newer."AgentId" = version."AgentId" AND newer."Number" > version."Number")
              AND EXISTS (SELECT 1 FROM users actor WHERE actor."Id" = {ownerId} AND actor."Role" = ANY({UserRoles})
                  AND (actor."Role" <> 'department_head'
                    OR EXISTS (SELECT 1 FROM department_shared_agents shared WHERE shared."AgentId" = {agentId})
                    OR EXISTS (SELECT 1 FROM agent_departments scope JOIN user_departments member ON member."DepartmentId" = scope."DepartmentId"
                               WHERE scope."AgentId" = {agentId} AND member."UserId" = {ownerId})))
              AND (EXISTS (SELECT 1 FROM agent_user_access access WHERE access."AgentId" = version."AgentId" AND access."UserId" = {ownerId})
                   OR EXISTS (SELECT 1 FROM agent_group_access access JOIN group_memberships member ON member."GroupId" = access."GroupId"
                              WHERE access."AgentId" = version."AgentId" AND member."UserId" = {ownerId}))
            RETURNING *
            """).AsNoTracking().ToListAsync(token);
        return created.SingleOrDefault();
    }
}
