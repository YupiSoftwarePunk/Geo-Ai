using System.Text.RegularExpressions;
using doc_reader.Contracts;
using doc_reader.Data.Entities;
using doc_reader.Services.Abstractions;
using Microsoft.AspNetCore.Identity;

namespace doc_reader.Services;

public sealed record AccountLogin(UserResponse User, Guid SessionId, DateTime ExpiresAtUtc);
public enum DeleteAccountResult { Deleted, NotFound, OwnAccount, LastAdministrator }

public sealed class AccountService(IAccountStore store, IChatStore chats, IPasswordHasher<AppUser> passwords, ICurrentUser currentUser)
{
    public static UserResponse ToResponse(AppUser user) => new(user.Id, user.Username, user.Role, user.CreatedAtUtc);

    private AppUser CreateUser(string username, string password, string role)
    {
        var user = new AppUser { Username = username, NormalizedUsername = username.ToUpperInvariant(), Role = role };
        user.PasswordHash = passwords.HashPassword(user, password);
        return user;
    }

    public async Task<UserResponse?> CreateAsync(string username, string password, string role, CancellationToken token)
    {
        var user = CreateUser(username, password, role);
        return await store.TryCreateAsync(user, token) ? ToResponse(user) : null;
    }

    public async Task BootstrapAsync(string? username, string? password, CancellationToken token = default)
    {
        if (await store.AnyUsersAsync(token)) return;
        username ??= "admin";
        if (!Regex.IsMatch(username, @"\A[a-zA-Z0-9_.-]{3,100}\z") || password is null || password.Length is < 12 or > 128)
            throw new InvalidInitialAdministratorException();
        await store.CreateInitialAdminAsync(CreateUser(username, password, "admin"), token);
    }

    public async Task<AccountLogin?> LoginAsync(string username, string password, CancellationToken token)
    {
        var user = await store.FindByNameAsync(username.Trim().ToUpperInvariant(), token);
        if (user is null || user.LockoutEndUtc > DateTime.UtcNow) return null;
        var verification = passwords.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
        {
            user.FailedLoginAttempts++;
            if (user.FailedLoginAttempts >= 5)
            {
                user.LockoutEndUtc = DateTime.UtcNow.AddMinutes(5);
                user.FailedLoginAttempts = 0;
            }
            await store.SaveAsync(token);
            return null;
        }
        user.FailedLoginAttempts = 0;
        user.LockoutEndUtc = null;
        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = passwords.HashPassword(user, password);
        var expiry = DateTime.UtcNow.AddHours(8);
        var session = new AuthSession { UserId = user.Id, ExpiresAtUtc = expiry };
        store.AddSession(session);
        await store.SaveAsync(token);
        return new AccountLogin(ToResponse(user), session.Id, expiry);
    }

    public async Task<bool> ValidateSessionAsync(Guid userId, Guid sessionId, string? role, CancellationToken token)
    {
        if (!await store.IsSessionValidAsync(userId, sessionId, DateTime.UtcNow, token)) return false;
        var user = await store.FindByIdAsync(userId, token);
        return user is not null && user.Role == role;
    }

    public async Task<UserResponse?> MeAsync(CancellationToken token)
    {
        var user = await store.FindByIdAsync(currentUser.UserId, token);
        return user is null ? null : ToResponse(user);
    }
    public Task LogoutAsync(CancellationToken token) => store.RevokeSessionAsync(currentUser.SessionId, token);
    public async Task<IReadOnlyList<UserResponse>> ListAsync(CancellationToken token) =>
        (await store.ListAsync(token)).Select(ToResponse).ToArray();

    public async Task<IReadOnlyList<ChatSummaryResponse>?> GetChatsAsync(Guid userId, CancellationToken token) =>
        await store.FindByIdAsync(userId, token) is null ? null : await chats.ListAsync(userId, token);

    public async Task<IReadOnlyList<ChatMessageResponse>?> GetMessagesAsync(Guid userId, Guid chatId, long? beforeId, int limit, CancellationToken token) =>
        (await chats.GetMessagesAsync(userId, chatId, beforeId, Math.Clamp(limit, 1, 100), token))?.Select(ChatService.ToResponse).ToArray();

    public async Task<DeleteAccountResult> DeleteAsync(Guid userId, CancellationToken token)
    {
        if (userId == currentUser.UserId) return DeleteAccountResult.OwnAccount;
        await using var transaction = await store.BeginDeletionAsync(token);
        var user = await store.FindForDeletionAsync(userId, token);
        if (user is null) return DeleteAccountResult.NotFound;
        if (user.Role == "admin" && !await store.OtherAdminExistsAsync(userId, token)) return DeleteAccountResult.LastAdministrator;
        await store.DeleteAsync(user, token);
        await transaction.CommitAsync(token);
        return DeleteAccountResult.Deleted;
    }
}
