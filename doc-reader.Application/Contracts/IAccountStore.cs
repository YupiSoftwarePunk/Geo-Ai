using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IAccountStore
{
    Task<bool> AnyUsersAsync(CancellationToken token);
    Task<AppUser?> FindByNameAsync(string normalizedName, CancellationToken token);
    Task<IStoreTransaction> BeginLoginAsync(CancellationToken token);
    Task<AppUser?> FindForLoginAsync(string normalizedName, CancellationToken token);
    Task<AppUser?> FindByIdAsync(Guid id, CancellationToken token);
    Task<IReadOnlyList<AppUser>> ListAsync(Guid actorId, int offset, int limit, string? search, CancellationToken token);
    Task<bool> TryCreateAsync(Guid actorId, AppUser user, string requestId, DateTime occurredAtUtc, CancellationToken token);
    Task CreateInitialAdminAsync(AppUser admin, CancellationToken token);
    Task<bool> TryCreateSessionAsync(AuthSession session, string expectedRole, CancellationToken token);
    Task SaveAsync(CancellationToken token);
    void AddAuthenticationEvent(AuditEvent entry);
    Task<bool> IsSessionValidAsync(Guid userId, Guid sessionId, DateTime now, CancellationToken token);
    Task RevokeSessionAsync(Guid sessionId, CancellationToken token, string? requestId = null, DateTime? occurredAtUtc = null);
    Task<IStoreTransaction> BeginDeletionAsync(Guid actorId, CancellationToken token);
    Task<AppUser?> FindForDeletionAsync(Guid id, CancellationToken token);
    Task<bool> OtherAdminExistsAsync(Guid id, CancellationToken token);
    Task<bool> HasOwnedDocumentsAsync(Guid id, CancellationToken token);
    Task<bool> HasAuthoredConfigurationAsync(Guid id, CancellationToken token);
    Task DeleteAsync(Guid actorId, AppUser user, string requestId, DateTime occurredAtUtc, CancellationToken token);
}
