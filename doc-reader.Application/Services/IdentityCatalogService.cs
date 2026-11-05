using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
namespace doc_reader.Application.Services;

public sealed class IdentityCatalogService(IIdentityCatalogStore store, PaginationOptions pagination)
{
    public Task<GroupResponse?> FindGroupAsync(Guid actorId, Guid groupId, CancellationToken token) => store.FindGroupAsync(actorId, groupId, token);
    public async Task<PageResult<GroupResponse>> ListGroupsAsync(Guid actorId, ListPageRequest page, CancellationToken token, string? search = null)
    {
        var limit = pagination.GetLimit(page.Limit);
        return PageResult.FromOffset(await store.ListGroupsAsync(actorId, page.Offset, limit + 1, token,
            string.IsNullOrWhiteSpace(search) ? null : search.Trim()), limit, page.Offset);
    }
    public async Task<PageResult<RoleResponse>> ListRolesAsync(Guid actorId, ListPageRequest page, CancellationToken token)
    {
        var limit = pagination.GetLimit(page.Limit);
        return PageResult.FromOffset(await store.ListRolesAsync(actorId, page.Offset, limit + 1, token), limit, page.Offset);
    }
    public Task<GroupResponse> SaveGroupAsync(Guid actorId, Guid? groupId, string name, string requestId, CancellationToken token)
    {
        Validate(actorId, groupId, requestId);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Group name is required.");
        return store.SaveGroupAsync(actorId, groupId, name.Trim(), requestId, token);
    }
    public Task DeleteGroupAsync(Guid actorId, Guid groupId, string requestId, CancellationToken token)
    {
        Validate(actorId, groupId, requestId);
        return store.DeleteGroupAsync(actorId, groupId, requestId, token);
    }
    private static void Validate(Guid actorId, Guid? groupId, string requestId)
    {
        if (actorId == Guid.Empty || groupId == Guid.Empty || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64) throw new ArgumentException("Invalid identity command.");
    }
}
