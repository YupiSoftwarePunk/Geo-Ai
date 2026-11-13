using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Services;

public sealed class AuditService(IAuditStore store)
{
    public async Task<PageResult<AuditEventResponse>> ListAsync(Guid userId, ListPageRequest page, PaginationOptions pagination, CancellationToken token, AuditEventFilter? filter = null)
    {
        filter ??= new AuditEventFilter();
        filter.Validate();
        var limit = pagination.GetLimit(page.Limit);
        return PageResult.FromOffset((await store.ReadAssignedFilteredAsync(userId, page.Offset, limit + 1, filter, token)).Select(ToResponse).ToArray(), limit, page.Offset);
    }
    public async Task<AuditEventResponse?> GetAsync(Guid userId, Guid eventId, CancellationToken token)
    {
        var entry = await store.FindAssignedAsync(userId, eventId, token);
        return entry is null ? null : ToResponse(entry);
    }
    private static AuditEventResponse ToResponse(AuditEvent entry) => new(entry.Id, entry.ActorUserId, entry.Action, entry.EntityType, entry.EntityId, new(entry.OccurredAtUtc), entry.RequestId);
    public async Task<AccessPolicy> ReplaceAccessAsync(Guid actorId, Guid eventId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null)
    {
        expectedAccess?.Validate();
        if (actorId == Guid.Empty || eventId == Guid.Empty || users is null || groups is null ||
            users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid audit assignment.");
        var access = new AccessPolicy(users.Distinct().Order().ToArray(), groups.Distinct().Order().ToArray());
        await store.ReplaceAccessAsync(actorId, eventId, access.UserIds, access.GroupIds, requestId, token, expectedAccess);
        return access;
    }
}
