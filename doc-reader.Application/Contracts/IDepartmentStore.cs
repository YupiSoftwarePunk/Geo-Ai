using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IDepartmentStore
{
    Task<DepartmentResponse> CreateAsync(Guid actorId, string name, string requestId, CancellationToken token);
    Task<IReadOnlyList<DepartmentResponse>> ListAsync(Guid actorId, int offset, int limit, CancellationToken token);
    Task<UserDepartmentsResponse> GetUserAsync(Guid actorId, Guid userId, CancellationToken token);
    Task<DepartmentScopeResponse> GetScopeAsync(Guid actorId, DepartmentResource resource, Guid id, CancellationToken token);
    Task<UserDepartmentsResponse> ReplaceUserAsync(Guid actorId, Guid userId, IReadOnlyList<Guid> departments, string requestId, CancellationToken token);
    Task<DepartmentScopeResponse> ReplaceScopeAsync(Guid actorId, DepartmentResource resource, Guid id,
        bool shared, IReadOnlyList<Guid> departments, string requestId, CancellationToken token);
}
