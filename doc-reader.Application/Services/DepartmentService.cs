using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Models;
using doc_reader.Application.Options;

namespace doc_reader.Application.Services;

public sealed class DepartmentService(IDepartmentStore store, PaginationOptions pagination)
{
    public Task<UserDepartmentsResponse> GetUserAsync(Guid actorId, Guid userId, CancellationToken token) => store.GetUserAsync(actorId, userId, token);
    public Task<DepartmentScopeResponse> GetScopeAsync(Guid actorId, DepartmentResource resource, Guid id, CancellationToken token) => store.GetScopeAsync(actorId, resource, id, token);
    public Task<DepartmentResponse> CreateAsync(Guid actorId, string name, string requestId, CancellationToken token)
    {
        Validate(actorId, requestId);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Department name is required.");
        return store.CreateAsync(actorId, name.Trim(), requestId, token);
    }
    public async Task<PageResult<DepartmentResponse>> ListAsync(Guid actorId, ListPageRequest page, CancellationToken token)
    {
        var limit = pagination.GetLimit(page.Limit);
        return PageResult.FromOffset(await store.ListAsync(actorId, page.Offset, limit + 1, token), limit, page.Offset);
    }
    public Task<UserDepartmentsResponse> ReplaceUserAsync(Guid actorId, Guid userId, IReadOnlyList<Guid> departments, string requestId, CancellationToken token)
    {
        Validate(actorId, requestId);
        if (userId == Guid.Empty) throw new ArgumentException("User ID is required.");
        return store.ReplaceUserAsync(actorId, userId, Normalize(departments), requestId, token);
    }
    public Task<DepartmentScopeResponse> ReplaceScopeAsync(Guid actorId, DepartmentResource resource, Guid id,
        bool shared, IReadOnlyList<Guid> departments, string requestId, CancellationToken token)
    {
        Validate(actorId, requestId);
        if (id == Guid.Empty || !Enum.IsDefined(resource)) throw new ArgumentException("Invalid department resource.");
        var ids = Normalize(departments);
        if (shared && ids.Length != 0) throw new ArgumentException("Shared scope cannot contain departments.");
        return store.ReplaceScopeAsync(actorId, resource, id, shared, ids, requestId, token);
    }
    private static Guid[] Normalize(IReadOnlyList<Guid> departments)
    {
        if (departments is null || departments.Any(id => id == Guid.Empty)) throw new ArgumentException("Invalid department IDs.");
        return departments.Distinct().Order().ToArray();
    }
    private static void Validate(Guid actor, string request)
    {
        if (actor == Guid.Empty || string.IsNullOrWhiteSpace(request) || request.Length > 64) throw new ArgumentException("Invalid department command.");
    }
}
