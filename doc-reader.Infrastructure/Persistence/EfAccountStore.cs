using System.Text.Json;
using doc_reader.Infrastructure.Persistence;
using doc_reader.Domain.Entities;
using doc_reader.Domain.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using doc_reader.Application.Exceptions;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfAccountStore(ChatDbContext database) : IAccountStore
{
    public Task<bool> AnyUsersAsync(CancellationToken token) => database.Users.AnyAsync(token);
    public Task<AppUser?> FindByNameAsync(string name, CancellationToken token) => database.Users.SingleOrDefaultAsync(user => user.NormalizedUsername == name, token);
    public async Task<IStoreTransaction> BeginLoginAsync(CancellationToken token)
    {
        var transaction = await database.Database.BeginTransactionAsync(token);
        try
        {
            // Same table-before-row order as session creation, role changes and deletion.
            await database.Database.ExecuteSqlRawAsync("LOCK TABLE users IN ROW EXCLUSIVE MODE", token);
            return new StoreTransaction(transaction);
        }
        catch { await transaction.DisposeAsync(); throw; }
    }

    public async Task<AppUser?> FindForLoginAsync(string name, CancellationToken token)
    {
        if (database.Database.CurrentTransaction is null) throw new InvalidOperationException("Login requires a transaction.");
        var user = await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE \"NormalizedUsername\" = {name} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (user is null) return null;
        // Authentication middleware may already have loaded this account before the lock was acquired.
        foreach (var entry in database.ChangeTracker.Entries<AppUser>().Where(entry => entry.Entity.Id == user.Id).ToArray())
            entry.State = EntityState.Detached;
        database.Users.Attach(user);
        return user;
    }
    public async Task<AppUser?> FindByIdAsync(Guid id, CancellationToken token) => await database.Users.FindAsync([id], token);
    public async Task<IReadOnlyList<AppUser>> ListAsync(Guid actorId, int offset, int limit, string? search, CancellationToken token)
    {
        if (!await database.Users.AnyAsync(actor => actor.Id == actorId && actor.Role == SystemRoles.SystemAdmin, token))
            throw new ResourceAccessDeniedException();
        var query = database.Users.AsNoTracking().Where(user => database.Users.Any(actor => actor.Id == actorId && actor.Role == SystemRoles.SystemAdmin));
        if (IdentitySearchPattern.Create(search) is { } pattern) query = query.Where(user => EF.Functions.ILike(user.Username, pattern, "\\"));
        return await query.OrderBy(user => user.CreatedAtUtc).ThenBy(user => user.Id).Skip(offset).Take(limit).ToArrayAsync(token);
    }
    public async Task<bool> TryCreateAsync(Guid actorId, AppUser user, string requestId, DateTime occurredAtUtc, CancellationToken token)
    {
        ValidateAdministrationCommand(actorId, requestId);
        await using var transaction = await BeginLoginAsync(token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        database.Users.Add(user);
        var audit = AccountAudit(actorId, user, "user.created", requestId, occurredAtUtc);
        database.AuditEvents.Add(audit);
        try
        {
            await database.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_users_NormalizedUsername" })
        {
            database.Entry(user).State = EntityState.Detached;
            database.Entry(audit).State = EntityState.Detached;
            return false;
        }
    }

    public async Task CreateInitialAdminAsync(AppUser admin, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        database.Users.Add(admin);
        await database.SaveChangesAsync(token);
        await database.Chats.Where(chat => chat.UserId == null).ExecuteUpdateAsync(updates => updates.SetProperty(chat => chat.UserId, admin.Id), token);
        await transaction.CommitAsync(token);
    }

    public async Task<bool> TryCreateSessionAsync(AuthSession session, string expectedRole, CancellationToken token)
    {
        await using var transaction = database.Database.CurrentTransaction is null
            ? await database.Database.BeginTransactionAsync(token) : null;
        // Login can supply the outer transaction; direct callers retain the same atomic guard.
        // Acquire before any row/session write, in the same order as role changes/deletions.
        // Different accounts can log in concurrently; role changes wait and then revoke these sessions.
        await database.Database.ExecuteSqlRawAsync("LOCK TABLE users IN ROW EXCLUSIVE MODE", token);
        var current = await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE \"Id\" = {session.UserId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (current is null || !SystemRoles.IsKnown(expectedRole) || current.Role != expectedRole) return false;
        database.AuthSessions.Add(session);
        await database.SaveChangesAsync(token);
        if (transaction is not null) await transaction.CommitAsync(token);
        return true;
    }
    public async Task SaveAsync(CancellationToken token) => await database.SaveChangesAsync(token);
    public void AddAuthenticationEvent(AuditEvent entry) => database.AuditEvents.Add(entry);
    public Task<bool> IsSessionValidAsync(Guid userId, Guid sessionId, DateTime now, CancellationToken token) =>
        database.AuthSessions.AsNoTracking().AnyAsync(session => session.Id == sessionId && session.UserId == userId && session.ExpiresAtUtc > now, token);
    public async Task RevokeSessionAsync(Guid sessionId, CancellationToken token, string? requestId = null, DateTime? occurredAtUtc = null)
    {
        await using var transaction = await BeginLoginAsync(token);
        var session = await database.AuthSessions.FromSqlInterpolated($"SELECT * FROM auth_sessions WHERE \"Id\" = {sessionId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (session is null) return;
        await database.AuthSessions.Where(item => item.Id == sessionId).ExecuteDeleteAsync(token);
        AddAuthenticationEvent(AuthenticationAudit.Create(AuthenticationEventKind.Logout, session.UserId, occurredAtUtc ?? DateTime.UtcNow, requestId));
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task<IStoreTransaction> BeginDeletionAsync(Guid actorId, CancellationToken token)
    {
        var transaction = await database.Database.BeginTransactionAsync(token);
        try
        {
            // Serialize competing deletions to protect the final administrator.
            await database.Database.ExecuteSqlRawAsync("LOCK TABLE users IN SHARE ROW EXCLUSIVE MODE", token);
            await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
            return new StoreTransaction(transaction);
        }
        catch { await transaction.DisposeAsync(); throw; }
    }

    public async Task<AppUser?> FindForDeletionAsync(Guid id, CancellationToken token)
    {
        if (database.Database.CurrentTransaction is null) throw new InvalidOperationException("Deletion requires a transaction.");
        var user = await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE \"Id\" = {id} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(token);
        foreach (var entry in database.ChangeTracker.Entries<AppUser>().Where(entry => entry.Entity.Id == id).ToArray())
            entry.State = EntityState.Detached;
        return user;
    }

    public Task<bool> OtherAdminExistsAsync(Guid id, CancellationToken token) => database.Users.AnyAsync(user => user.Id != id && user.Role == SystemRoles.SystemAdmin, token);
    public Task<bool> HasOwnedDocumentsAsync(Guid id, CancellationToken token) => database.Documents.AnyAsync(document => document.OwnerId == id, token);
    public async Task<bool> HasAuthoredConfigurationAsync(Guid id, CancellationToken token) =>
        await database.AgentVersions.AnyAsync(version => version.UpdatedByUserId == id, token) ||
        await database.KnowledgeSources.AnyAsync(source => source.UpdatedByUserId == id, token);
    public async Task DeleteAsync(Guid actorId, AppUser user, string requestId, DateTime occurredAtUtc, CancellationToken token)
    {
        ValidateAdministrationCommand(actorId, requestId);
        if (database.Database.CurrentTransaction is null) throw new InvalidOperationException("Deletion requires a transaction.");
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        database.AuditEvents.Add(AccountAudit(actorId, user, "user.deleted", requestId, occurredAtUtc));
        await database.Chats.Where(chat => chat.UserId == user.Id).ExecuteDeleteAsync(token);
        database.Users.Remove(user);
        await database.SaveChangesAsync(token);
    }

    private static void ValidateAdministrationCommand(Guid actorId, string requestId)
    {
        if (actorId == Guid.Empty || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid account administration command.");
    }

    private static AuditEvent AccountAudit(Guid actorId, AppUser user, string action, string requestId, DateTime occurredAtUtc) => new()
    {
        ActorUserId = actorId,
        Action = action,
        EntityType = "user",
        EntityId = user.Id.ToString(),
        RequestId = requestId,
        OccurredAtUtc = occurredAtUtc,
        Changes = JsonSerializer.Serialize(new { user.Role })
    };

    private sealed class StoreTransaction(IDbContextTransaction transaction) : IStoreTransaction
    {
        public Task CommitAsync(CancellationToken token) => transaction.CommitAsync(token);
        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
