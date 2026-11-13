using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;
namespace doc_reader.Infrastructure.Persistence;

public sealed class EfIdentityCatalogStore(ChatDbContext database) : IIdentityCatalogStore
{
    public Task<GroupResponse?> FindGroupAsync(Guid actorId, Guid groupId, CancellationToken token) => new EfGroupMembershipStore(database).FindGroupAsync(actorId, groupId, token);
    public async Task<IReadOnlyList<GroupResponse>> ListGroupsAsync(Guid actorId, int offset, int limit, CancellationToken token, string? search = null)
    {
        if (!await database.Users.AnyAsync(actor => actor.Id == actorId && actor.Role == SystemRoles.SystemAdmin, token))
            throw new ResourceAccessDeniedException();
        var query = database.Groups.AsNoTracking().Where(group => database.Users.Any(actor => actor.Id == actorId && actor.Role == SystemRoles.SystemAdmin));
        if (IdentitySearchPattern.Create(search) is { } pattern) query = query.Where(group => EF.Functions.ILike(group.Name, pattern, "\\"));
        return await query
            .OrderBy(group => group.Id).Skip(offset).Take(limit).Select(group => new GroupResponse(group.Id, group.Name,
                database.GroupMemberships.Where(member => member.GroupId == group.Id).OrderBy(member => member.UserId).Select(member => member.UserId).ToArray())).ToArrayAsync(token);
    }
    public async Task<IReadOnlyList<RoleResponse>> ListRolesAsync(Guid actorId, int offset, int limit, CancellationToken token) =>
        await database.Roles.AsNoTracking().Where(role => database.Users.Any(actor => actor.Id == actorId && actor.Role == SystemRoles.SystemAdmin))
            .OrderBy(role => role.Id).Skip(offset).Take(limit).Select(role => new RoleResponse(role.Id, role.Name, role.Description)).ToArrayAsync(token);
    public async Task<GroupResponse> SaveGroupAsync(Guid actorId, Guid? groupId, string name, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        var group = groupId.HasValue ? await LockGroupAsync(groupId.Value, token) : new AppGroup();
        var oldName = group.Name; group.Name = name;
        if (!groupId.HasValue) database.Groups.Add(group);
        Audit(actorId, group.Id, groupId.HasValue ? "group.updated" : "group.created", requestId, new { NameChanged = !string.Equals(oldName, name, StringComparison.Ordinal) });
        await database.SaveChangesAsync(token);
        var members = await database.GroupMemberships.Where(member => member.GroupId == group.Id).OrderBy(member => member.UserId).Select(member => member.UserId).ToArrayAsync(token);
        await transaction.CommitAsync(token); return new(group.Id, group.Name, members);
    }
    public async Task DeleteGroupAsync(Guid actorId, Guid groupId, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        var group = await LockGroupAsync(groupId, token);
        if (await database.AgentGroupAccess.AnyAsync(access => access.GroupId == groupId, token) ||
            await database.KnowledgeSourceGroupAccess.AnyAsync(access => access.GroupId == groupId, token) ||
            await database.DocumentGroupAccess.AnyAsync(access => access.GroupId == groupId, token) ||
            await database.AuditGroupAccess.AnyAsync(access => access.GroupId == groupId, token)) throw new GroupInUseException();
        var members = await database.GroupMemberships.Where(member => member.GroupId == groupId).OrderBy(member => member.UserId).Select(member => member.UserId).ToArrayAsync(token);
        database.Groups.Remove(group); Audit(actorId, groupId, "group.deleted", requestId, new { UserIds = members });
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
    }
    private async Task<AppGroup> LockGroupAsync(Guid groupId, CancellationToken token) =>
        await database.Groups.FromSqlInterpolated($"SELECT * FROM groups WHERE \"Id\" = {groupId} FOR UPDATE").SingleOrDefaultAsync(token) ?? throw new KeyNotFoundException("Group not found.");
    private void Audit(Guid actorId, Guid groupId, string action, string requestId, object changes) => database.AuditEvents.Add(new AuditEvent
    {
        ActorUserId = actorId,
        EntityType = "group",
        EntityId = groupId.ToString(),
        Action = action,
        RequestId = requestId,
        Changes = JsonSerializer.Serialize(changes)
    });
}
