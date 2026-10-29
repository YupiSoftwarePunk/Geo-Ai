using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IUserRoleStore
{
    Task<ChangeUserRoleResult> ChangeRoleAsync(Guid actorId, Guid userId, string role, string requestId, CancellationToken token);
}
