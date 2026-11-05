using doc_reader.Application.DTO.Administration;
namespace doc_reader.Application.Contracts;

public interface IIdentityCatalogStore
{
    Task<GroupResponse?> FindGroupAsync(Guid actorId, Guid groupId, CancellationToken token);
    Task<IReadOnlyList<GroupResponse>> ListGroupsAsync(Guid actorId, int offset, int limit, CancellationToken token, string? search = null);
    Task<IReadOnlyList<RoleResponse>> ListRolesAsync(Guid actorId, int offset, int limit, CancellationToken token);
    Task<GroupResponse> SaveGroupAsync(Guid actorId, Guid? groupId, string name, string requestId, CancellationToken token);
    Task DeleteGroupAsync(Guid actorId, Guid groupId, string requestId, CancellationToken token);
}
