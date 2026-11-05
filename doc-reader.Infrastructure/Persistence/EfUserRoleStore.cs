using doc_reader.Application.Exceptions;
using System.Text.Json;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfUserRoleStore(ChatDbContext database) : IUserRoleStore
{
    public Task<UserResponse?> FindUserAsync(Guid actorId, Guid userId, CancellationToken token) => database.Users.AsNoTracking()
        .Where(user => user.Id == userId && (actorId == userId || database.Users.Any(actor => actor.Id == actorId && actor.Role == SystemRoles.SystemAdmin)))
        .Select(user => new UserResponse(user.Id, user.Username, user.Role, user.CreatedAtUtc)).SingleOrDefaultAsync(token);
    public async Task<ChangeUserRoleResult> ChangeRoleAsync(Guid actorId, Guid userId, string role, string requestId, CancellationToken token, string? expectedRole = null)
    {
        if (actorId == Guid.Empty || userId == Guid.Empty || !SystemRoles.IsKnown(role) ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64 || expectedRole is not null && !SystemRoles.IsKnown(expectedRole))
            throw new ArgumentException("Invalid user role command.");
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        // Same lock and order as account deletion; also excludes concurrent session creation.
        await database.Database.ExecuteSqlRawAsync("LOCK TABLE users IN SHARE ROW EXCLUSIVE MODE", token);
        await ConfigurationWriteAuthorization.RequireAdministratorAsync(database, actorId, token);
        var user = await database.Users.AsNoTracking().SingleOrDefaultAsync(item => item.Id == userId, token);
        if (user is null) return ChangeUserRoleResult.NotFound;
        if (user.Role == role) return ChangeUserRoleResult.Unchanged;
        if (expectedRole is not null && user.Role != expectedRole) throw new AccessStateConflictException();
        if (user.Role == SystemRoles.SystemAdmin &&
            !await database.Users.AnyAsync(item => item.Id != userId && item.Role == SystemRoles.SystemAdmin, token))
            return ChangeUserRoleResult.LastAdministrator;

        await database.Users.Where(item => item.Id == userId).ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Role, role), token);
        var revokedSessions = await database.AuthSessions.Where(session => session.UserId == userId).ExecuteDeleteAsync(token);
        database.AuditEvents.Add(new AuditEvent
        {
            ActorUserId = actorId,
            Action = "user.role_changed",
            EntityType = "user",
            EntityId = userId.ToString(),
            RequestId = requestId,
            Changes = JsonSerializer.Serialize(new { OldRole = user.Role, Role = role, RevokedSessions = revokedSessions })
        });
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        // ExecuteUpdate/Delete bypass tracking; future reads in this scope must use current data.
        foreach (var entry in database.ChangeTracker.Entries<AppUser>().Where(entry => entry.Entity.Id == userId).ToArray())
            entry.State = EntityState.Detached;
        foreach (var entry in database.ChangeTracker.Entries<AuthSession>().Where(entry => entry.Entity.UserId == userId).ToArray())
            entry.State = EntityState.Detached;
        return ChangeUserRoleResult.Changed;
    }
}
