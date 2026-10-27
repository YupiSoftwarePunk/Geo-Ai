using System.Text.Json;
using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfKnowledgeSourceStore(ChatDbContext database) : IKnowledgeSourceStore
{
    private static readonly string[] ManagerRoles = SystemRoles.All.Where(role => Permissions.Allows(role, Permissions.ManageAssignedKnowledge)).ToArray();

    public Task<bool> CanManageAsync(Guid userId, Guid sourceId, CancellationToken token) =>
        database.KnowledgeSources.AnyAsync(source => source.Id == sourceId &&
            database.Users.Any(user => user.Id == userId && ManagerRoles.Contains(user.Role)) &&
            (source.Users.Any(access => access.UserId == userId) || source.Groups.Any(access =>
                database.GroupMemberships.Any(member => member.GroupId == access.GroupId && member.UserId == userId))), token);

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
