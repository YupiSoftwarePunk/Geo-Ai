using doc_reader.Application.Models;
using System.Text.Json;
using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using doc_reader.Application.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfKnowledgeSourceStore(ChatDbContext database) : IKnowledgeSourceStore
{
    private static readonly string[] ManagerRoles = SystemRoles.All.Where(role => Permissions.Allows(role, Permissions.ManageAssignedKnowledge)).ToArray();

    private IQueryable<KnowledgeSource> Managed(Guid actorId) => database.KnowledgeSources.AsNoTracking().Include(source => source.Users).Include(source => source.Groups)
        .Where(source => database.Users.Any(user => user.Id == actorId && ManagerRoles.Contains(user.Role)) &&
            (source.Users.Any(access => access.UserId == actorId) || source.Groups.Any(access => database.GroupMemberships.Any(member => member.UserId == actorId && member.GroupId == access.GroupId))));
    public async Task<IReadOnlyList<KnowledgeSource>> ListManagedAsync(Guid actorId, int offset, int limit, CancellationToken token) =>
        await Managed(actorId).OrderBy(source => source.Id).Skip(offset).Take(limit).ToArrayAsync(token);
    public Task<KnowledgeSource?> FindManagedAsync(Guid actorId, Guid sourceId, CancellationToken token) => Managed(actorId).SingleOrDefaultAsync(source => source.Id == sourceId, token);
    public async Task<bool> DeleteAsync(Guid actorId, Guid sourceId, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        // Missing and unassigned sources are indistinguishable at the HTTP boundary.
        var source = await KnowledgeWriteAuthorization.RequireManagerAsync(database, actorId, sourceId, token);
        if (await database.DocumentKnowledgeSources.AnyAsync(link => link.KnowledgeSourceId == sourceId, token) ||
            await database.Set<AgentVersionKnowledgeSource>().AnyAsync(link => link.KnowledgeSourceId == sourceId, token) ||
            await database.ProcessingJobs.AnyAsync(job => job.KnowledgeSourceId == sourceId, token)) throw new KnowledgeSourceInUseException();
        database.KnowledgeSources.Remove(source);
        AddAudit(actorId, sourceId, "knowledge_source.deleted", requestId, new { source.ChangeVersion });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }

    public Task<bool> CanManageAsync(Guid userId, Guid sourceId, CancellationToken token) =>
        Managed(userId).AnyAsync(source => source.Id == sourceId, token);

    public async Task<KnowledgeSource> UpdateAsync(Guid actorId, Guid sourceId, string name, string description, bool enabled,
        string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || sourceId == Guid.Empty || string.IsNullOrWhiteSpace(name) || description is null ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64) throw new ArgumentException("Invalid knowledge source update.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var source = await KnowledgeWriteAuthorization.RequireManagerAsync(database, actorId, sourceId, token);
        source.Name = name.Trim(); source.Description = description; source.IsEnabled = enabled;
        source.ChangeVersion = checked(source.ChangeVersion + 1);
        source.UpdatedByUserId = actorId; source.UpdatedAtUtc = DateTime.UtcNow;
        source.Users = await database.KnowledgeSourceUserAccess.AsNoTracking().Where(access => access.KnowledgeSourceId == sourceId).ToListAsync(token);
        source.Groups = await database.KnowledgeSourceGroupAccess.AsNoTracking().Where(access => access.KnowledgeSourceId == sourceId).ToListAsync(token);
        await database.KnowledgeSources.Where(item => item.Id == sourceId).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.Name, source.Name).SetProperty(item => item.Description, description)
            .SetProperty(item => item.IsEnabled, enabled).SetProperty(item => item.ChangeVersion, source.ChangeVersion)
            .SetProperty(item => item.UpdatedByUserId, actorId).SetProperty(item => item.UpdatedAtUtc, source.UpdatedAtUtc), token);
        AddAudit(actorId, sourceId, "knowledge_source.updated", requestId, new { source.ChangeVersion, source.IsEnabled });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        DetachSource(sourceId);
        return source;
    }

    public async Task ReplaceAccessAsync(Guid actorId, Guid sourceId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null)
    {
        expectedAccess?.Validate();
        if (actorId == Guid.Empty || sourceId == Guid.Empty || users is null || groups is null ||
            users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid knowledge source assignment.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        var source = await database.KnowledgeSources.FromSqlInterpolated($"SELECT * FROM knowledge_sources WHERE \"Id\" = {sourceId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(token) ?? throw new KeyNotFoundException("Knowledge source not found.");
        var oldUsers = await database.KnowledgeSourceUserAccess.Where(access => access.KnowledgeSourceId == sourceId).Select(access => access.UserId).ToArrayAsync(token);
        var oldGroups = await database.KnowledgeSourceGroupAccess.Where(access => access.KnowledgeSourceId == sourceId).Select(access => access.GroupId).ToArrayAsync(token);
        if (new AccessAssignmentState(users.ToArray(), groups.ToArray()).Matches(oldUsers, oldGroups))
        {
            await transaction.CommitAsync(token);
            return;
        }
        if (expectedAccess is not null && !expectedAccess.Matches(oldUsers, oldGroups))
            throw new AccessStateConflictException();
        await database.KnowledgeSourceUserAccess.Where(access => access.KnowledgeSourceId == sourceId).ExecuteDeleteAsync(token);
        await database.KnowledgeSourceGroupAccess.Where(access => access.KnowledgeSourceId == sourceId).ExecuteDeleteAsync(token);
        foreach (var entry in database.ChangeTracker.Entries<KnowledgeSourceUserAccess>().Where(entry => entry.Entity.KnowledgeSourceId == sourceId).ToArray()) entry.State = EntityState.Detached;
        foreach (var entry in database.ChangeTracker.Entries<KnowledgeSourceGroupAccess>().Where(entry => entry.Entity.KnowledgeSourceId == sourceId).ToArray()) entry.State = EntityState.Detached;
        database.KnowledgeSourceUserAccess.AddRange(users.Distinct().Select(id => new KnowledgeSourceUserAccess { KnowledgeSourceId = sourceId, UserId = id }));
        database.KnowledgeSourceGroupAccess.AddRange(groups.Distinct().Select(id => new KnowledgeSourceGroupAccess { KnowledgeSourceId = sourceId, GroupId = id }));
        var version = checked(source.ChangeVersion + 1);
        var now = DateTime.UtcNow;
        await database.KnowledgeSources.Where(item => item.Id == sourceId).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.ChangeVersion, version).SetProperty(item => item.UpdatedAtUtc, now).SetProperty(item => item.UpdatedByUserId, actorId), token);
        AddAudit(actorId, sourceId, "knowledge_source.access_replaced", requestId,
            new { OldUsers = oldUsers, OldGroups = oldGroups, Users = users.Distinct().Order(), Groups = groups.Distinct().Order(), ChangeVersion = version });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        DetachSource(sourceId);
    }

    private void DetachSource(Guid sourceId)
    {
        foreach (var entry in database.ChangeTracker.Entries<KnowledgeSource>().Where(entry => entry.Entity.Id == sourceId).ToArray()) entry.State = EntityState.Detached;
    }

    private void AddAudit(Guid actorId, Guid sourceId, string action, string requestId, object changes) => database.AuditEvents.Add(new AuditEvent
    {
        ActorUserId = actorId,
        EntityType = "knowledge_source",
        EntityId = sourceId.ToString(),
        Action = action,
        RequestId = requestId,
        Changes = JsonSerializer.Serialize(changes)
    });

    public async Task<KnowledgeSource> SaveAsync(Guid actorId, Guid? sourceId, string name, string description, bool enabled,
        IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        KnowledgeSource source;
        Guid[] oldUsers = [], oldGroups = [];
        if (sourceId is null)
        {
            source = new KnowledgeSource();
            database.KnowledgeSources.Add(source);
        }
        else
        {
            source = await database.KnowledgeSources.FromSqlInterpolated($"SELECT * FROM knowledge_sources WHERE \"Id\" = {sourceId.Value} FOR UPDATE")
                .SingleOrDefaultAsync(token) ?? throw new KeyNotFoundException("Knowledge source not found.");
            oldUsers = await database.KnowledgeSourceUserAccess.Where(access => access.KnowledgeSourceId == source.Id).Select(access => access.UserId).ToArrayAsync(token);
            oldGroups = await database.KnowledgeSourceGroupAccess.Where(access => access.KnowledgeSourceId == source.Id).Select(access => access.GroupId).ToArrayAsync(token);
            await database.KnowledgeSourceUserAccess.Where(access => access.KnowledgeSourceId == source.Id).ExecuteDeleteAsync(token);
            await database.KnowledgeSourceGroupAccess.Where(access => access.KnowledgeSourceId == source.Id).ExecuteDeleteAsync(token);
            foreach (var entry in database.ChangeTracker.Entries<KnowledgeSourceUserAccess>().Where(entry => entry.Entity.KnowledgeSourceId == source.Id).ToArray()) entry.State = EntityState.Detached;
            foreach (var entry in database.ChangeTracker.Entries<KnowledgeSourceGroupAccess>().Where(entry => entry.Entity.KnowledgeSourceId == source.Id).ToArray()) entry.State = EntityState.Detached;
            source.Users.Clear(); source.Groups.Clear();
            source.ChangeVersion = checked(source.ChangeVersion + 1);
        }
        source.Name = name.Trim(); source.Description = description; source.IsEnabled = enabled;
        source.UpdatedByUserId = actorId; source.UpdatedAtUtc = DateTime.UtcNow;
        database.KnowledgeSourceUserAccess.AddRange(users.Distinct().Select(id => new KnowledgeSourceUserAccess { KnowledgeSourceId = source.Id, UserId = id }));
        database.KnowledgeSourceGroupAccess.AddRange(groups.Distinct().Select(id => new KnowledgeSourceGroupAccess { KnowledgeSourceId = source.Id, GroupId = id }));
        database.AuditEvents.Add(new AuditEvent
        {
            ActorUserId = actorId,
            EntityType = "knowledge_source",
            EntityId = source.Id.ToString(),
            Action = "knowledge_source.configuration_saved",
            RequestId = requestId,
            Changes = JsonSerializer.Serialize(new { source.ChangeVersion, source.IsEnabled, OldUsers = oldUsers, OldGroups = oldGroups, Users = users.Distinct().Order(), Groups = groups.Distinct().Order() })
        });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return source;
    }
}
