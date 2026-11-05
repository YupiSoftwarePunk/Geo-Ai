using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
namespace doc_reader.Tests;

internal sealed class EmptyIdentityCatalogStore : IIdentityCatalogStore
{
    public Task<GroupResponse?> FindGroupAsync(Guid actorId, Guid groupId, CancellationToken token) => Task.FromResult<GroupResponse?>(null);
    public Task<IReadOnlyList<GroupResponse>> ListGroupsAsync(Guid actorId, int offset, int limit, CancellationToken token, string? search = null) => Task.FromResult<IReadOnlyList<GroupResponse>>([]);
    public Task<IReadOnlyList<RoleResponse>> ListRolesAsync(Guid actorId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<RoleResponse>>([]);
    public Task<GroupResponse> SaveGroupAsync(Guid actorId, Guid? groupId, string name, string requestId, CancellationToken token) => throw new KeyNotFoundException();
    public Task DeleteGroupAsync(Guid actorId, Guid groupId, string requestId, CancellationToken token) => throw new KeyNotFoundException();
}
