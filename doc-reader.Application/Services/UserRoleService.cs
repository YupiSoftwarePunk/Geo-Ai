using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Domain.Authorization;
using doc_reader.Application.DTO.Accounts;

namespace doc_reader.Application.Services;

public sealed class UserRoleService(IUserRoleStore store)
{
    public Task<UserResponse?> FindUserAsync(Guid actorId, Guid userId, CancellationToken token) => store.FindUserAsync(actorId, userId, token);
    public Task<ChangeUserRoleResult> ChangeRoleAsync(Guid actorId, Guid userId, string role, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || userId == Guid.Empty || !SystemRoles.IsKnown(role) ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid user role command.");
        return store.ChangeRoleAsync(actorId, userId, role, requestId, token);
    }
}
