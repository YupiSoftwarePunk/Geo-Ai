using doc_reader.Application.Models;
using doc_reader.Application.DTO.Accounts;

namespace doc_reader.Application.Contracts;

public interface IUserRoleStore
{
    Task<UserResponse?> FindUserAsync(Guid actorId, Guid userId, CancellationToken token);
    Task<ChangeUserRoleResult> ChangeRoleAsync(Guid actorId, Guid userId, string role, string requestId, CancellationToken token, string? expectedRole = null);
}
