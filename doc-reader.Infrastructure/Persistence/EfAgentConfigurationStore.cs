using doc_reader.Application.Models;
using System.Text.Json;
using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using doc_reader.Application.DTO.Agents;
using Npgsql;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfAgentConfigurationStore(ChatDbContext database) : IAgentConfigurationStore
{
    private static readonly string[] UserRoles = SystemRoles.All.Where(role => Permissions.Allows(role, Permissions.UseAssignedAgents)).ToArray();

    private IQueryable<AgentVersion> AdministrativeVersions(Guid actorId) => database.AgentVersions.AsNoTracking()
        .Include(version => version.KnowledgeSources).Where(_ => database.Users.Any(user => user.Id == actorId && user.Role == SystemRoles.SystemAdmin));

    private async Task RequireReaderAsync(Guid actorId, CancellationToken token)
    {
        if (!await database.Users.AnyAsync(user => user.Id == actorId && user.Role == SystemRoles.SystemAdmin, token)) throw new ResourceAccessDeniedException();
    }

    public async Task<IReadOnlyList<AgentVersion>> ListForAdministrationAsync(Guid actorId, int offset, int limit, CancellationToken token)
    {
        await RequireReaderAsync(actorId, token);
        return await AdministrativeVersions(actorId).Where(version => !database.AgentVersions.Any(newer => newer.AgentId == version.AgentId && newer.Number > version.Number))
            .OrderBy(version => version.AgentId).Skip(offset).Take(limit).ToArrayAsync(token);
    }

    public async Task<AgentVersion?> FindForAdministrationAsync(Guid actorId, Guid agentId, Guid? versionId, CancellationToken token)
    {
        await RequireReaderAsync(actorId, token);
        var versions = AdministrativeVersions(actorId).Where(version => version.AgentId == agentId);
        if (versionId.HasValue) return await versions.SingleOrDefaultAsync(version => version.Id == versionId.Value, token);
        return await versions.OrderByDescending(version => version.Number).FirstOrDefaultAsync(token);
    }

    public async Task<IReadOnlyList<AgentVersion>?> ListVersionsAsync(Guid actorId, Guid agentId, int offset, int limit, CancellationToken token)
    {
        await RequireReaderAsync(actorId, token);
        if (!await database.Agents.AnyAsync(agent => agent.Id == agentId, token)) return null;
        return await AdministrativeVersions(actorId).Where(version => version.AgentId == agentId).OrderByDescending(version => version.Number)
            .Skip(offset).Take(limit).ToArrayAsync(token);
    }

    public async Task<bool> DeleteAsync(Guid actorId, Guid agentId, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        var agent = await database.Agents.FromSqlInterpolated($"SELECT * FROM agents WHERE \"Id\" = {agentId} FOR UPDATE").SingleOrDefaultAsync(token);
        if (agent is null) return false;
        if (await database.Chats.AnyAsync(chat => chat.AgentId == agentId, token)) throw new AgentInUseException();
        try
        {
            var versions = database.AgentVersions.Where(version => version.AgentId == agentId).Select(version => version.Id);
            await database.Set<AgentVersionKnowledgeSource>().Where(link => versions.Contains(link.AgentVersionId)).ExecuteDeleteAsync(token);
            await database.AgentVersions.Where(version => version.AgentId == agentId).ExecuteDeleteAsync(token);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            // A concurrent chat insertion may win after the first check; the FK still protects history.
            throw new AgentInUseException();
        }
        database.Agents.Remove(agent);
        database.AuditEvents.Add(new() { ActorUserId = actorId, EntityType = "agent", EntityId = agentId.ToString(), Action = "agent.deleted", RequestId = requestId });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }

    public async Task<AgentVersion> SaveAsync(Guid actorId, Guid? agentId, AgentVersion configuration, string requestId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        var result = await SaveVersionAsync(actorId, agentId, configuration, requestId, "agent.configuration_saved", null, null, token);
        await transaction.CommitAsync(token);
        return result;
    }

    public async Task<AgentVersion> ReplaceAccessAsync(Guid actorId, Guid agentId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null)
    {
        expectedAccess?.Validate();
        if (actorId == Guid.Empty || agentId == Guid.Empty || users is null || groups is null ||
            users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid agent assignment.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        if (await database.Agents.FromSqlInterpolated($"SELECT * FROM agents WHERE \"Id\" = {agentId} FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(token) is null) throw new KeyNotFoundException("Agent not found.");
        var latest = await database.AgentVersions.AsNoTracking().Include(version => version.KnowledgeSources)
            .Where(version => version.AgentId == agentId).OrderByDescending(version => version.Number).FirstAsync(token);
        var oldUsers = await database.AgentUserAccess.Where(access => access.AgentId == agentId).Select(access => access.UserId).ToArrayAsync(token);
        var oldGroups = await database.AgentGroupAccess.Where(access => access.AgentId == agentId).Select(access => access.GroupId).ToArrayAsync(token);
        if (new AccessAssignmentState(users.ToArray(), groups.ToArray()).Matches(oldUsers, oldGroups))
        {
            await transaction.CommitAsync(token);
            return latest;
        }
        if (expectedAccess is not null && !expectedAccess.Matches(oldUsers, oldGroups))
            throw new AccessStateConflictException();
        var configuration = new AgentVersion
        {
            Name = latest.Name,
            Description = latest.Description,
            Status = latest.Status,
            SystemInstructions = latest.SystemInstructions,
            RequiresDocumentGrounding = latest.RequiresDocumentGrounding,
            Model = latest.Model,
            ContextTokens = latest.ContextTokens,
            Temperature = latest.Temperature,
            MaxOutputTokens = latest.MaxOutputTokens,
            AllowedTools = latest.AllowedTools,
            ResponseFormat = latest.ResponseFormat,
            UserIds = users.Distinct().Order().ToArray(),
            GroupIds = groups.Distinct().Order().ToArray(),
            KnowledgeSources = latest.KnowledgeSources.Select(source => new AgentVersionKnowledgeSource { KnowledgeSourceId = source.KnowledgeSourceId }).ToList()
        };
        var result = await SaveVersionAsync(actorId, agentId, configuration, requestId, "agent.access_replaced", oldUsers, oldGroups, token);
        await transaction.CommitAsync(token);
        return result;
    }

    private async Task<AgentVersion> SaveVersionAsync(Guid actorId, Guid? agentId, AgentVersion configuration, string requestId,
        string action, Guid[]? oldUsers, Guid[]? oldGroups, CancellationToken token)
    {
        Agent agent;
        long number;
        if (agentId is null)
        {
            agent = new Agent();
            database.Agents.Add(agent);
            number = 1;
        }
        else
        {
            agent = await database.Agents.FromSqlInterpolated($"SELECT * FROM agents WHERE \"Id\" = {agentId.Value} FOR UPDATE")
                .SingleOrDefaultAsync(token) ?? throw new KeyNotFoundException("Agent not found.");
            number = checked((await database.AgentVersions.Where(version => version.AgentId == agent.Id)
                .MaxAsync(version => (long?)version.Number, token) ?? 0) + 1);
            await database.AgentUserAccess.Where(access => access.AgentId == agent.Id).ExecuteDeleteAsync(token);
            await database.AgentGroupAccess.Where(access => access.AgentId == agent.Id).ExecuteDeleteAsync(token);
            foreach (var entry in database.ChangeTracker.Entries<AgentUserAccess>().Where(entry => entry.Entity.AgentId == agent.Id).ToArray()) entry.State = EntityState.Detached;
            foreach (var entry in database.ChangeTracker.Entries<AgentGroupAccess>().Where(entry => entry.Entity.AgentId == agent.Id).ToArray()) entry.State = EntityState.Detached;
            agent.Users.Clear(); agent.Groups.Clear();
        }
        configuration.Id = Guid.NewGuid();
        configuration.AgentId = agent.Id;
        configuration.Number = number;
        configuration.UpdatedByUserId = actorId;
        configuration.UpdatedAtUtc = DateTime.UtcNow;
        database.AgentVersions.Add(configuration);
        if (configuration.RequiresDocumentGrounding && (agentId is null ||
            !await database.Set<AgentGroundingPolicy>().AnyAsync(policy => policy.AgentId == agent.Id, token)))
        {
            // Existing idempotency records can replay pre-policy ungrounded answers.
            // Do not label such a history as protected without migrating those records.
            if (agentId is not null && await database.Chats.AnyAsync(chat => chat.AgentId == agent.Id, token))
                throw new AgentInUseException();
            database.Set<AgentGroundingPolicy>().Add(new() { AgentId = agent.Id });
        }
        database.AgentUserAccess.AddRange(configuration.UserIds.Distinct().Select(id => new AgentUserAccess { AgentId = agent.Id, UserId = id }));
        database.AgentGroupAccess.AddRange(configuration.GroupIds.Distinct().Select(id => new AgentGroupAccess { AgentId = agent.Id, GroupId = id }));
        database.AuditEvents.Add(new AuditEvent
        {
            ActorUserId = actorId,
            EntityType = "agent",
            EntityId = agent.Id.ToString(),
            Action = action,
            RequestId = requestId,
            Changes = JsonSerializer.Serialize(new
            {
                VersionId = configuration.Id,
                Number = number,
                configuration.Status,
                GroundingRequested = configuration.RequiresDocumentGrounding,
                configuration.UserIds,
                configuration.GroupIds,
                OldUsers = oldUsers,
                OldGroups = oldGroups,
                KnowledgeSourceIds = configuration.KnowledgeSources.Select(source => source.KnowledgeSourceId).Order().ToArray()
            })
        });
        await database.SaveChangesAsync(token);
        return configuration;
    }

    public async Task<IReadOnlyList<AgentVersion>> GetVersionsAsync(Guid actorId, Guid agentId, CancellationToken token)
    {
        if (!await database.Users.AnyAsync(user => user.Id == actorId && user.Role == SystemRoles.SystemAdmin, token))
            throw new ResourceAccessDeniedException();
        return await database.AgentVersions.AsNoTracking().Include(version => version.KnowledgeSources)
            .Where(version => version.AgentId == agentId && database.Users.Any(user => user.Id == actorId && user.Role == SystemRoles.SystemAdmin))
            .OrderBy(version => version.Number).ToArrayAsync(token);
    }

    public Task<AgentVersion?> GetAvailableAsync(Guid userId, Guid agentId, CancellationToken token) =>
        Available(userId).Include(version => version.KnowledgeSources).SingleOrDefaultAsync(version => version.AgentId == agentId, token);

    public async Task<IReadOnlyList<AgentResponse>> ListAvailableAsync(Guid userId, int offset, int limit, CancellationToken token) =>
        await Available(userId).OrderBy(version => version.AgentId).Skip(offset).Take(limit)
            .Select(version => new AgentResponse(version.AgentId, version.Name, version.Description, AgentStatus.Active)).ToArrayAsync(token);

    private IQueryable<AgentVersion> Available(Guid userId) =>
        database.AgentVersions.AsNoTracking()
            .Where(version => version.Status == AgentState.Active &&
                !database.AgentVersions.Any(newer => newer.AgentId == version.AgentId && newer.Number > version.Number) &&
                database.Users.Any(user => user.Id == userId && UserRoles.Contains(user.Role) &&
                    (user.Role != SystemRoles.DepartmentHead || database.DepartmentSharedAgents.Any(shared => shared.AgentId == version.AgentId) ||
                     database.AgentDepartments.Any(scope => scope.AgentId == version.AgentId &&
                         database.UserDepartments.Any(assignment => assignment.UserId == userId && assignment.DepartmentId == scope.DepartmentId)))) &&
                (database.AgentUserAccess.Any(access => access.AgentId == version.AgentId && access.UserId == userId) ||
                 database.AgentGroupAccess.Any(access => access.AgentId == version.AgentId &&
                     database.GroupMemberships.Any(member => member.GroupId == access.GroupId && member.UserId == userId))));
}
