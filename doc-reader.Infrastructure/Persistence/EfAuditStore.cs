using doc_reader.Application.Models;
using System.Text.Json;
using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfAuditStore(ChatDbContext database) : IAuditStore
{
    private static readonly string[] ReaderRoles = SystemRoles.All.Where(role => Permissions.Allows(role, Permissions.ReadAssignedAudit)).ToArray();

    private IQueryable<AuditEvent> Assigned(Guid userId) => database.AuditEvents.AsNoTracking().Where(entry =>
        database.Users.Any(user => user.Id == userId && ReaderRoles.Contains(user.Role)) &&
        (database.AuditUserAccess.Any(access => access.AuditEventId == entry.Id && access.UserId == userId) ||
         database.AuditGroupAccess.Any(access => access.AuditEventId == entry.Id && database.GroupMemberships.Any(member => member.GroupId == access.GroupId && member.UserId == userId))))
        .Select(entry => new AuditEvent
        {
            Id = entry.Id,
            ActorUserId = entry.ActorUserId,
            Action = entry.Action,
            EntityType = entry.EntityType,
            EntityId = entry.EntityId,
            OccurredAtUtc = entry.OccurredAtUtc,
            RequestId = entry.RequestId
        });

    public Task<AuditEvent?> FindAssignedAsync(Guid userId, Guid eventId, CancellationToken token) => Assigned(userId).SingleOrDefaultAsync(entry => entry.Id == eventId, token);

    public async Task<IReadOnlyList<AuditEvent>> ReadAssignedAsync(Guid userId, int offset, int limit, CancellationToken token)
    {
        if (offset < 0 || limit <= 0) throw new ArgumentException("Invalid audit page.");
        return await Assigned(userId)
            .OrderByDescending(entry => entry.OccurredAtUtc).ThenBy(entry => entry.Id).Skip(offset).Take(limit).ToArrayAsync(token);
    }

    public async Task<IReadOnlyList<AuditEvent>> ReadAssignedFilteredAsync(Guid userId, int offset, int limit, AuditEventFilter filter, CancellationToken token)
    {
        filter.Validate();
        if (offset < 0 || limit <= 0) throw new ArgumentException("Invalid audit page.");
        var query = Assigned(userId);
        if (filter.FromUtc is { } from) query = query.Where(entry => entry.OccurredAtUtc >= from.UtcDateTime);
        if (filter.ToUtc is { } to) query = query.Where(entry => entry.OccurredAtUtc <= to.UtcDateTime);
        if (filter.ActorUserId is { } actor) query = query.Where(entry => entry.ActorUserId == actor);
        query = filter.Category switch
        {
            "authentication" => query.Where(entry => entry.Action.StartsWith("authentication.")),
            "configuration" => query.Where(entry => entry.Action.EndsWith(".configuration_saved") || entry.Action == "system_settings.updated"),
            "access" => query.Where(entry => entry.Action.EndsWith(".access_replaced") || entry.Action == "user.role_changed" || entry.Action == "group.members_replaced" || entry.Action.EndsWith(".departments_replaced")),
            "document" => query.Where(entry => entry.Action.StartsWith("document.")),
            "error" => query.Where(entry => entry.Action == "system.error" || entry.Action == "processing_job.failed"),
            _ => query
        };
        return await query.OrderByDescending(entry => entry.OccurredAtUtc).ThenBy(entry => entry.Id).Skip(offset).Take(limit).ToArrayAsync(token);
    }

    public async Task ReplaceAccessAsync(Guid actorId, Guid eventId, IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null)
    {
        expectedAccess?.Validate();
        if (users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid audit assignment.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        if (await database.AuditEvents.FromSqlInterpolated($"SELECT * FROM audit_events WHERE \"Id\" = {eventId} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync(token) is null)
            throw new KeyNotFoundException("Audit event not found.");
        var oldUsers = await database.AuditUserAccess.Where(access => access.AuditEventId == eventId).Select(access => access.UserId).ToArrayAsync(token);
        var oldGroups = await database.AuditGroupAccess.Where(access => access.AuditEventId == eventId).Select(access => access.GroupId).ToArrayAsync(token);
        if (new AccessAssignmentState(users.ToArray(), groups.ToArray()).Matches(oldUsers, oldGroups))
        {
            await transaction.CommitAsync(token);
            return;
        }
        if (expectedAccess is not null && !expectedAccess.Matches(oldUsers, oldGroups))
            throw new AccessStateConflictException();
        await database.AuditUserAccess.Where(access => access.AuditEventId == eventId).ExecuteDeleteAsync(token);
        await database.AuditGroupAccess.Where(access => access.AuditEventId == eventId).ExecuteDeleteAsync(token);
        foreach (var entry in database.ChangeTracker.Entries<AuditUserAccess>().Where(entry => entry.Entity.AuditEventId == eventId).ToArray()) entry.State = EntityState.Detached;
        foreach (var entry in database.ChangeTracker.Entries<AuditGroupAccess>().Where(entry => entry.Entity.AuditEventId == eventId).ToArray()) entry.State = EntityState.Detached;
        database.AuditUserAccess.AddRange(users.Distinct().Select(id => new AuditUserAccess { AuditEventId = eventId, UserId = id }));
        database.AuditGroupAccess.AddRange(groups.Distinct().Select(id => new AuditGroupAccess { AuditEventId = eventId, GroupId = id }));
        database.AuditEvents.Add(new AuditEvent
        {
            ActorUserId = actorId,
            Action = "audit.access_replaced",
            EntityType = "audit_event",
            EntityId = eventId.ToString(),
            RequestId = requestId,
            Changes = JsonSerializer.Serialize(new { OldUsers = oldUsers, OldGroups = oldGroups, Users = users, Groups = groups })
        });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }
}
