using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using doc_reader.Application.Exceptions;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfAgentChatStore(ChatDbContext database) : IAgentChatStore
{
    private static readonly string[] UserRoles = SystemRoles.All.Where(role => Permissions.Allows(role, Permissions.UseAssignedAgents)).ToArray();

    // Existing history remains readable for an assigned owner even when the agent is disabled.
    // Active latest version is additionally required by CreateAsync and future generation, not by archival reads.
    private IQueryable<Chat> Accessible(Guid ownerId) => database.Chats.AsNoTracking().Where(chat =>
        chat.UserId == ownerId && chat.AgentId != null && chat.AgentVersionId != null &&
        database.Users.Any(user => user.Id == ownerId && UserRoles.Contains(user.Role) &&
            (user.Role != SystemRoles.DepartmentHead || database.DepartmentSharedAgents.Any(shared => shared.AgentId == chat.AgentId) ||
                database.AgentDepartments.Any(scope => scope.AgentId == chat.AgentId && database.UserDepartments.Any(member => member.UserId == ownerId && member.DepartmentId == scope.DepartmentId)))) &&
        (database.AgentUserAccess.Any(access => access.AgentId == chat.AgentId && access.UserId == ownerId) ||
            database.AgentGroupAccess.Any(access => access.AgentId == chat.AgentId && database.GroupMemberships.Any(member => member.UserId == ownerId && member.GroupId == access.GroupId))));

    public async Task<IReadOnlyList<Chat>> ListAsync(Guid ownerId, int offset, int limit, CancellationToken token) =>
        await Accessible(ownerId).OrderByDescending(chat => chat.UpdatedAtUtc).ThenBy(chat => chat.Id).Skip(offset).Take(limit).ToArrayAsync(token);

    public Task<Chat?> FindAsync(Guid ownerId, Guid chatId, CancellationToken token) => Accessible(ownerId).SingleOrDefaultAsync(chat => chat.Id == chatId, token);

    public async Task<Chat?> RenameAsync(Guid ownerId, Guid chatId, string title, CancellationToken token)
    {
        var changed = await Accessible(ownerId).Where(chat => chat.Id == chatId).ExecuteUpdateAsync(update =>
            update.SetProperty(chat => chat.Title, title).SetProperty(chat => chat.UpdatedAtUtc, DateTime.UtcNow), token);
        return changed == 0 ? null : await FindAsync(ownerId, chatId, token);
    }

    public async Task<bool> DeleteAsync(Guid ownerId, Guid chatId, CancellationToken token) =>
        await Accessible(ownerId).Where(chat => chat.Id == chatId).ExecuteDeleteAsync(token) != 0;

    public async Task<IReadOnlyList<ChatMessage>?> GetMessagesAsync(Guid ownerId, Guid chatId, long? beforeId, int? limit, CancellationToken token)
    {
        if (!await Accessible(ownerId).AnyAsync(chat => chat.Id == chatId, token)) return null;
        if (await database.ChatMessages.AnyAsync(message => message.ChatId == chatId && !message.DocumentAccessTracked &&
                (message.UsedDocuments || message.Sources.Length > 0), token)) throw new ResourceAccessDeniedException();
        var accessibleIds = Accessible(ownerId).Select(chat => chat.Id);
        var query = database.ChatMessages.AsNoTracking().Include(message => message.DocumentReferences).Where(message =>
            message.ChatId == chatId && accessibleIds.Contains(message.ChatId));
        if (beforeId.HasValue) query = query.Where(message => message.Id < beforeId.Value);
        query = query.OrderByDescending(message => message.Id);
        if (limit.HasValue) query = query.Take(limit.Value);
        var messages = await query.ToArrayAsync(token);
        Array.Reverse(messages);
        return messages;
    }

    public async Task<IReadOnlyList<ChatMessage>?> GetExportMessagesAsync(Guid ownerId, Guid chatId, int maxMessages, int maxBytes, CancellationToken token)
    {
        if (maxMessages <= 0 || maxMessages == int.MaxValue || maxBytes <= 0) throw new FeatureNotConfiguredException();
        if (!await Accessible(ownerId).AnyAsync(chat => chat.Id == chatId, token)) return null;
        if (await database.ChatMessages.AnyAsync(message => message.ChatId == chatId && !message.DocumentAccessTracked &&
                (message.UsedDocuments || message.Sources.Length > 0), token)) throw new ResourceAccessDeniedException();
        var expected = await database.ChatMessages.Where(message => message.ChatId == chatId)
            .OrderByDescending(message => message.Id).Take(maxMessages + 1).CountAsync(token);
        if (expected > maxMessages) throw new ChatExportTooLargeException();
        // Keep the cumulative bound in the same SQL statement that reads the rows.
        // JSON/text arrays and reference rows are included in the database budget.
        var safeIds = database.Database.SqlQuery<long>($"""
            SELECT bounded."Id" AS "Value" FROM (
              SELECT m."Id", SUM(octet_length(m."Content")::bigint + COALESCE(octet_length(m."Error"), 0)
                + octet_length(m."SourceFragments"::text) + octet_length(array_to_string(m."Sources", ''))
                + COALESCE((SELECT SUM(pg_column_size(r))::bigint FROM message_document_references r WHERE r."MessageId" = m."Id"), 0))
                OVER (ORDER BY m."Id" DESC) AS used
              FROM (SELECT * FROM chat_messages WHERE "ChatId" = {chatId} ORDER BY "Id" DESC LIMIT {maxMessages + 1}) m
            ) bounded WHERE bounded.used <= {maxBytes}
            """);
        var accessible = Accessible(ownerId).Select(chat => chat.Id);
        var messages = await database.ChatMessages.AsNoTracking().Include(message => message.DocumentReferences)
            .Where(message => message.ChatId == chatId && accessible.Contains(message.ChatId) && safeIds.Contains(message.Id))
            .OrderByDescending(message => message.Id).Take(maxMessages + 1).ToArrayAsync(token);
        if (messages.Length != expected) throw new ChatExportTooLargeException();
        Array.Reverse(messages);
        return messages;
    }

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
