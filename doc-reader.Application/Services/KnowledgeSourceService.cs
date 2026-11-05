using doc_reader.Application.Contracts;
using doc_reader.Domain.Entities;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.KnowledgeSources;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Models;
using doc_reader.Application.Options;

namespace doc_reader.Application.Services;

public sealed class KnowledgeSourceService(IKnowledgeSourceStore store)
{
    public async Task<PageResult<KnowledgeSourceResponse>> ListAsync(Guid actorId, ListPageRequest page, PaginationOptions pagination, CancellationToken token)
    {
        var limit = pagination.GetLimit(page.Limit);
        return PageResult.FromOffset((await store.ListManagedAsync(actorId, page.Offset, limit + 1, token)).Select(ToResponse).ToArray(), limit, page.Offset);
    }
    public async Task<KnowledgeSourceResponse?> GetAsync(Guid actorId, Guid sourceId, CancellationToken token)
    {
        var source = await store.FindManagedAsync(actorId, sourceId, token);
        return source is null ? null : ToResponse(source);
    }
    public Task<bool> DeleteAsync(Guid actorId, Guid sourceId, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || sourceId == Guid.Empty || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64) throw new ArgumentException("Invalid source deletion.");
        return store.DeleteAsync(actorId, sourceId, requestId, token);
    }
    public static KnowledgeSourceResponse ToResponse(KnowledgeSource source) => new(source.Id, source.Name, source.Description, source.IsEnabled,
        new(source.Users.Select(access => access.UserId).Order().ToArray(), source.Groups.Select(access => access.GroupId).Order().ToArray()));

    public async Task<AccessPolicy> ReplaceAccessAsync(Guid actorId, Guid sourceId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null)
    {
        expectedAccess?.Validate();
        if (actorId == Guid.Empty || sourceId == Guid.Empty || users is null || groups is null ||
            users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid knowledge source assignment.");
        var access = new AccessPolicy(users.Distinct().Order().ToArray(), groups.Distinct().Order().ToArray());
        await store.ReplaceAccessAsync(actorId, sourceId, access.UserIds, access.GroupIds, requestId, token, expectedAccess);
        return access;
    }

    public Task<KnowledgeSource> UpdateAsync(Guid actorId, Guid sourceId, string name, string description, bool enabled,
        string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || sourceId == Guid.Empty || string.IsNullOrWhiteSpace(name) || description is null ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid knowledge source update.");
        return store.UpdateAsync(actorId, sourceId, name.Trim(), description, enabled, requestId, token);
    }

    public Task<KnowledgeSource> SaveAsync(Guid actorId, Guid? sourceId, string name, string description, bool enabled,
        IReadOnlyCollection<Guid> users, IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || sourceId == Guid.Empty || string.IsNullOrWhiteSpace(name) || description is null ||
            users is null || groups is null || users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid knowledge source configuration.");
        return store.SaveAsync(actorId, sourceId, name.Trim(), description, enabled, users.Distinct().Order().ToArray(),
            groups.Distinct().Order().ToArray(), requestId, token);
    }
}
