using System.Linq.Expressions;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfDepartmentStore(ChatDbContext database) : IDepartmentStore
{
    public async Task<UserDepartmentsResponse> GetUserAsync(Guid actorId, Guid userId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        if (await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE \"Id\" = {userId} FOR SHARE").AsNoTracking().SingleOrDefaultAsync(token) is null)
            throw new KeyNotFoundException("User not found.");
        var ids = await database.UserDepartments.Where(item => item.UserId == userId).OrderBy(item => item.DepartmentId).Select(item => item.DepartmentId).ToArrayAsync(token);
        await transaction.CommitAsync(token);
        return new(userId, ids);
    }

    public async Task<DepartmentScopeResponse> GetScopeAsync(Guid actorId, DepartmentResource resource, Guid id, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        bool shared;
        Guid[] ids;
        switch (resource)
        {
            case DepartmentResource.Agent:
                if (await database.Agents.FromSqlInterpolated($"SELECT * FROM agents WHERE \"Id\" = {id} FOR SHARE").AsNoTracking().SingleOrDefaultAsync(token) is null) throw new KeyNotFoundException("Agent not found.");
                shared = await database.DepartmentSharedAgents.AnyAsync(item => item.AgentId == id, token);
                ids = await database.AgentDepartments.Where(item => item.AgentId == id).OrderBy(item => item.DepartmentId).Select(item => item.DepartmentId).ToArrayAsync(token);
                break;
            case DepartmentResource.KnowledgeSource:
                if (await database.KnowledgeSources.FromSqlInterpolated($"SELECT * FROM knowledge_sources WHERE \"Id\" = {id} FOR SHARE").AsNoTracking().SingleOrDefaultAsync(token) is null) throw new KeyNotFoundException("Knowledge source not found.");
                shared = await database.DepartmentSharedSources.AnyAsync(item => item.KnowledgeSourceId == id, token);
                ids = await database.KnowledgeSourceDepartments.Where(item => item.KnowledgeSourceId == id).OrderBy(item => item.DepartmentId).Select(item => item.DepartmentId).ToArrayAsync(token);
                break;
            case DepartmentResource.Document:
                if (await database.Documents.FromSqlInterpolated($"SELECT * FROM documents WHERE \"Id\" = {id} FOR SHARE").AsNoTracking().SingleOrDefaultAsync(token) is null) throw new KeyNotFoundException("Document not found.");
                shared = await database.DepartmentSharedDocuments.AnyAsync(item => item.DocumentId == id, token);
                ids = await database.DocumentDepartments.Where(item => item.DocumentId == id).OrderBy(item => item.DepartmentId).Select(item => item.DepartmentId).ToArrayAsync(token);
                break;
            default: throw new ArgumentException("Invalid department resource.");
        }
        await transaction.CommitAsync(token);
        return new(shared, ids);
    }

    public async Task<DepartmentResponse> CreateAsync(Guid actorId, string name, string requestId, CancellationToken token)
    {
        Validate(actorId, requestId);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Department name is required.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        var department = new Department { Name = name.Trim() };
        database.Departments.Add(department);
        Audit(actorId, "department", department.Id, "department.created", requestId, new { department.Id });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(department.Id, department.Name);
    }

    public async Task<IReadOnlyList<DepartmentResponse>> ListAsync(Guid actorId, int offset, int limit, CancellationToken token)
    {
        if (offset < 0 || limit <= 0) throw new ArgumentException("Invalid department page.");
        if (!await database.Users.AnyAsync(user => user.Id == actorId && user.Role == SystemRoles.SystemAdmin, token))
            throw new ResourceAccessDeniedException();
        return await database.Departments.AsNoTracking()
            .Where(_ => database.Users.Any(user => user.Id == actorId && user.Role == SystemRoles.SystemAdmin))
            .OrderBy(item => item.Name).ThenBy(item => item.Id).Skip(offset).Take(limit)
            .Select(item => new DepartmentResponse(item.Id, item.Name)).ToArrayAsync(token);
    }

    public async Task<UserDepartmentsResponse> ReplaceUserAsync(Guid actorId, Guid userId, IReadOnlyList<Guid> departments, string requestId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(departments);
        Validate(actorId, requestId, departments);
        if (userId == Guid.Empty) throw new ArgumentException("User ID is required.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        // Same order as role/deletion commands: avoid crossing actor/target row locks.
        await database.Database.ExecuteSqlRawAsync("LOCK TABLE users IN SHARE ROW EXCLUSIVE MODE", token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        if (await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE \"Id\" = {userId} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync(token) is null)
            throw new KeyNotFoundException("User not found.");
        var old = await database.UserDepartments.Where(item => item.UserId == userId).Select(item => item.DepartmentId).ToArrayAsync(token);
        var ids = departments.Distinct().Order().ToArray();
        await ReplaceAsync(database.UserDepartments, item => item.UserId == userId,
            ids.Select(id => new UserDepartment { UserId = userId, DepartmentId = id }), token);
        Audit(actorId, "user", userId, "user.departments_replaced", requestId, new { OldDepartments = old, Departments = ids });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(userId, ids);
    }

    public async Task<DepartmentScopeResponse> ReplaceScopeAsync(Guid actorId, DepartmentResource resource, Guid id,
        bool shared, IReadOnlyList<Guid> departments, string requestId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(departments);
        Validate(actorId, requestId, departments);
        if (id == Guid.Empty || !Enum.IsDefined(resource) || shared && departments.Count != 0)
            throw new ArgumentException("Invalid department scope.");
        var ids = departments.Distinct().Order().ToArray();
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        Guid[] old;
        bool oldShared;
        string entity;
        switch (resource)
        {
            case DepartmentResource.Agent:
                if (await database.Agents.FromSqlInterpolated($"SELECT * FROM agents WHERE \"Id\" = {id} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync(token) is null)
                    throw new KeyNotFoundException("Agent not found.");
                old = await database.AgentDepartments.Where(item => item.AgentId == id).Select(item => item.DepartmentId).ToArrayAsync(token);
                oldShared = await database.DepartmentSharedAgents.AnyAsync(item => item.AgentId == id, token);
                await ReplaceAsync(database.AgentDepartments, item => item.AgentId == id, ids.Select(department => new AgentDepartment { AgentId = id, DepartmentId = department }), token);
                await ReplaceAsync(database.DepartmentSharedAgents, item => item.AgentId == id, shared ? [new DepartmentSharedAgent { AgentId = id }] : [], token);
                entity = "agent";
                break;
            case DepartmentResource.KnowledgeSource:
                if (await database.KnowledgeSources.FromSqlInterpolated($"SELECT * FROM knowledge_sources WHERE \"Id\" = {id} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync(token) is null)
                    throw new KeyNotFoundException("Knowledge source not found.");
                old = await database.KnowledgeSourceDepartments.Where(item => item.KnowledgeSourceId == id).Select(item => item.DepartmentId).ToArrayAsync(token);
                oldShared = await database.DepartmentSharedSources.AnyAsync(item => item.KnowledgeSourceId == id, token);
                await ReplaceAsync(database.KnowledgeSourceDepartments, item => item.KnowledgeSourceId == id, ids.Select(department => new KnowledgeSourceDepartment { KnowledgeSourceId = id, DepartmentId = department }), token);
                await ReplaceAsync(database.DepartmentSharedSources, item => item.KnowledgeSourceId == id, shared ? [new DepartmentSharedSource { KnowledgeSourceId = id }] : [], token);
                await database.KnowledgeSources.Where(item => item.Id == id).ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.ChangeVersion, item => item.ChangeVersion + 1).SetProperty(item => item.UpdatedByUserId, actorId).SetProperty(item => item.UpdatedAtUtc, DateTime.UtcNow), token);
                entity = "knowledge_source";
                break;
            case DepartmentResource.Document:
                if (await database.Documents.FromSqlInterpolated($"SELECT * FROM documents WHERE \"Id\" = {id} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync(token) is null)
                    throw new KeyNotFoundException("Document not found.");
                old = await database.DocumentDepartments.Where(item => item.DocumentId == id).Select(item => item.DepartmentId).ToArrayAsync(token);
                oldShared = await database.DepartmentSharedDocuments.AnyAsync(item => item.DocumentId == id, token);
                await ReplaceAsync(database.DocumentDepartments, item => item.DocumentId == id, ids.Select(department => new DocumentDepartment { DocumentId = id, DepartmentId = department }), token);
                await ReplaceAsync(database.DepartmentSharedDocuments, item => item.DocumentId == id, shared ? [new DepartmentSharedDocument { DocumentId = id }] : [], token);
                await database.Documents.Where(item => item.Id == id).ExecuteUpdateAsync(setters => setters.SetProperty(item => item.AccessVersion, item => item.AccessVersion + 1), token);
                entity = "document";
                break;
            default: throw new ArgumentException("Invalid department resource.");
        }
        Audit(actorId, entity, id, entity + ".department_scope_replaced", requestId,
            new { OldDepartments = old, OldShared = oldShared, Departments = ids, IsSharedAcrossDepartments = shared });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(shared, ids);
    }

    private async Task ReplaceAsync<T>(DbSet<T> set, Expression<Func<T, bool>> predicate, IEnumerable<T> rows, CancellationToken token) where T : class
    {
        await set.Where(predicate).ExecuteDeleteAsync(token);
        var matches = predicate.Compile();
        foreach (var entry in database.ChangeTracker.Entries<T>().Where(entry => matches(entry.Entity)).ToArray()) entry.State = EntityState.Detached;
        set.AddRange(rows);
    }
    private void Audit(Guid actor, string entity, Guid id, string action, string requestId, object changes) => database.AuditEvents.Add(new AuditEvent
    { ActorUserId = actor, EntityType = entity, EntityId = id.ToString(), Action = action, RequestId = requestId, Changes = JsonSerializer.Serialize(changes) });
    private static void Validate(Guid actor, string request, IReadOnlyList<Guid>? departments = null)
    {
        if (actor == Guid.Empty || string.IsNullOrWhiteSpace(request) || request.Length > 64 || departments?.Any(id => id == Guid.Empty) == true)
            throw new ArgumentException("Invalid department command.");
    }
}
