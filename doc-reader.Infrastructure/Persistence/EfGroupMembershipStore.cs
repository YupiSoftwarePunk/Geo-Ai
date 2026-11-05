using doc_reader.Application.Exceptions;
using System.Text.Json;
using doc_reader.Application.DTO.Administration;
using doc_reader.Domain.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfGroupMembershipStore(ChatDbContext database) : IGroupMembershipStore
{
    public Task<GroupResponse?> FindGroupAsync(Guid actorId, Guid groupId, CancellationToken token) => database.Groups.AsNoTracking()
        .Where(group => group.Id == groupId && database.Users.Any(actor => actor.Id == actorId && actor.Role == SystemRoles.SystemAdmin))
        .Select(group => new GroupResponse(group.Id, group.Name,
            database.GroupMemberships.Where(member => member.GroupId == group.Id).OrderBy(member => member.UserId).Select(member => member.UserId).ToArray()))
        .SingleOrDefaultAsync(token);
    public async Task<IReadOnlyList<Guid>> ReplaceMembersAsync(Guid actorId, Guid groupId, IReadOnlyCollection<Guid> userIds,
        string requestId, CancellationToken token, IReadOnlyCollection<Guid>? expectedMembers = null)
    {
        if (actorId == Guid.Empty || groupId == Guid.Empty || userIds is null || userIds.Any(id => id == Guid.Empty) ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64 || expectedMembers?.Any(id => id == Guid.Empty) == true)
            throw new ArgumentException("Invalid group membership command.");
        var requested = userIds.Distinct().Order().ToArray();
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        // Serialize replacements, including an empty group, and prevent concurrent deletion of the group.
        if (await database.Groups.FromSqlInterpolated($"SELECT * FROM groups WHERE \"Id\" = {groupId} FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(token) is null)
            throw new KeyNotFoundException("Group not found.");
        // Keep validated references alive until commit. Role changes of members do not affect membership.
        var existingUsers = await database.Users.FromSqlInterpolated(
                $"SELECT * FROM users WHERE \"Id\" = ANY({requested}) ORDER BY \"Id\" FOR KEY SHARE")
            .AsNoTracking().Select(user => user.Id).ToArrayAsync(token);
        if (existingUsers.Length != requested.Length) throw new KeyNotFoundException("Group member not found.");

        var previous = await database.GroupMemberships.AsNoTracking().Where(member => member.GroupId == groupId)
            .Select(member => member.UserId).ToArrayAsync(token);
        var added = requested.Except(previous).Order().ToArray();
        var removed = previous.Except(requested).Order().ToArray();
        if (added.Length != 0 || removed.Length != 0)
        {
            if (expectedMembers is not null && !previous.ToHashSet().SetEquals(expectedMembers))
                throw new AccessStateConflictException();
            await database.GroupMemberships.Where(member => member.GroupId == groupId && removed.Contains(member.UserId)).ExecuteDeleteAsync(token);
            foreach (var entry in database.ChangeTracker.Entries<GroupMembership>()
                         .Where(entry => entry.Entity.GroupId == groupId && removed.Contains(entry.Entity.UserId)).ToArray())
                entry.State = EntityState.Detached;
            database.GroupMemberships.AddRange(added.Select(id => new GroupMembership { GroupId = groupId, UserId = id }));
            database.AuditEvents.Add(new AuditEvent
            {
                ActorUserId = actorId,
                Action = "group.members_replaced",
                EntityType = "group",
                EntityId = groupId.ToString(),
                RequestId = requestId,
                Changes = JsonSerializer.Serialize(new { OldUsers = previous.Order().ToArray(), Users = requested, Added = added, Removed = removed })
            });
            await database.SaveChangesAsync(token);
        }
        await transaction.CommitAsync(token);
        return requested;
    }
}
