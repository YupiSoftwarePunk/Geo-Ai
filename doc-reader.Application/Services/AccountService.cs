using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Options;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Accounts;
using System.Text.RegularExpressions;
using doc_reader.Domain.Entities;
using doc_reader.Domain.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Application.Exceptions;

namespace doc_reader.Application.Services;

public sealed class AccountService(IAccountStore store, IChatStore chats, IUserPasswordHasher passwords, ICurrentUser currentUser, PaginationOptions pagination, IDocumentLibrary library,
    SessionLifetimeOptions sessions, TimeProvider clock, LoginProtectionOptions loginProtection)
{
    public static UserResponse ToResponse(AppUser user) => new(user.Id, user.Username, user.Role, user.CreatedAtUtc);

    private AppUser CreateUser(string username, string password, string role)
    {
        var user = new AppUser { Username = username, NormalizedUsername = username.ToUpperInvariant(), Role = role };
        user.PasswordHash = passwords.Hash(user, password);
        return user;
    }

    public async Task<UserResponse?> CreateAsync(string username, string password, string role, string requestId, CancellationToken token)
    {
        ValidateAdministrationRequest(requestId);
        if (!SystemRoles.IsKnown(role)) throw new ArgumentException("Unknown account role.", nameof(role));
        var user = CreateUser(username, password, role);
        return await store.TryCreateAsync(currentUser.UserId, user, requestId, clock.GetUtcNow().UtcDateTime, token) ? ToResponse(user) : null;
    }

    private void ValidateAdministrationRequest(string requestId)
    {
        if (currentUser.UserId == Guid.Empty || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid account administration command.");
    }

    public async Task BootstrapAsync(string? username, string? password, CancellationToken token = default)
    {
        if (await store.AnyUsersAsync(token)) return;
        username ??= "admin";
        if (!Regex.IsMatch(username, @"\A[a-zA-Z0-9_.-]{3,100}\z") || password is null || password.Length is < 12 or > 128)
            throw new InvalidInitialAdministratorException();
        await store.CreateInitialAdminAsync(CreateUser(username, password, SystemRoles.SystemAdmin), token);
    }

    public async Task<AccountLogin?> LoginAsync(string username, string password, CancellationToken token, string? requestId = null)
    {
        requestId ??= Guid.NewGuid().ToString("N");
        await using var transaction = await store.BeginLoginAsync(token);
        var user = await store.FindForLoginAsync(username.Trim().ToUpperInvariant(), token);
        if (user is null || !SystemRoles.IsKnown(user.Role) || user.LockoutEndUtc > clock.GetUtcNow().UtcDateTime)
        {
            passwords.VerifyDummy(password);
            store.AddAuthenticationEvent(AuthenticationAudit.Create(AuthenticationEventKind.LoginFailed, user?.Id, clock.GetUtcNow().UtcDateTime, requestId));
            await store.SaveAsync(token);
            await transaction.CommitAsync(token);
            return null;
        }
        var verification = passwords.Verify(user, password);
        if (verification == PasswordCheckResult.Failed)
        {
            if (user.FailedLoginAttempts >= loginProtection.MaxFailedAttempts - 1)
            {
                user.LockoutEndUtc = clock.GetUtcNow().UtcDateTime.Add(loginProtection.LockoutDuration);
                user.FailedLoginAttempts = 0;
                store.AddAuthenticationEvent(AuthenticationAudit.Create(AuthenticationEventKind.AccountLocked, user.Id, clock.GetUtcNow().UtcDateTime, requestId));
            }
            else user.FailedLoginAttempts++;
            store.AddAuthenticationEvent(AuthenticationAudit.Create(AuthenticationEventKind.LoginFailed, user.Id, clock.GetUtcNow().UtcDateTime, requestId));
            await store.SaveAsync(token);
            await transaction.CommitAsync(token);
            return null;
        }
        user.FailedLoginAttempts = 0;
        user.LockoutEndUtc = null;
        if (verification == PasswordCheckResult.RehashNeeded)
            user.PasswordHash = passwords.Hash(user, password);
        var now = clock.GetUtcNow().UtcDateTime;
        var expiry = now.Add(sessions.Lifetime);
        var session = new AuthSession { UserId = user.Id, ExpiresAtUtc = expiry };
        store.AddAuthenticationEvent(AuthenticationAudit.Create(AuthenticationEventKind.LoginSucceeded, user.Id, now, requestId));
        if (!await store.TryCreateSessionAsync(session, user.Role, token)) return null;
        await transaction.CommitAsync(token);
        return new AccountLogin(ToResponse(user), session.Id, expiry);
    }

    public async Task<bool> ValidateSessionAsync(Guid userId, Guid sessionId, string? role, CancellationToken token)
    {
        if (!await store.IsSessionValidAsync(userId, sessionId, clock.GetUtcNow().UtcDateTime, token)) return false;
        var user = await store.FindByIdAsync(userId, token);
        return user is not null && SystemRoles.IsKnown(user.Role) && user.Role == role;
    }

    public async Task<UserResponse?> MeAsync(CancellationToken token)
    {
        var user = await store.FindByIdAsync(currentUser.UserId, token);
        return user is null ? null : ToResponse(user);
    }
    public Task LogoutAsync(CancellationToken token, string? requestId = null) =>
        store.RevokeSessionAsync(currentUser.SessionId, token, requestId, clock.GetUtcNow().UtcDateTime);
    public async Task<PageResult<UserResponse>> ListAsync(ListPageRequest page, CancellationToken token, string? search = null)
    {
        var limit = pagination.GetLimit(page.Limit);
        var users = await store.ListAsync(currentUser.UserId, page.Offset, limit + 1, string.IsNullOrWhiteSpace(search) ? null : search.Trim(), token);
        return PageResult.FromOffset(users.Select(ToResponse).ToArray(), limit, page.Offset);
    }

    public async Task<PageResult<ChatSummaryResponse>?> GetChatsAsync(Guid userId, ListPageRequest page, CancellationToken token)
    {
        // Administrative access does not authorize reading another account's content.
        if (userId != currentUser.UserId) return null;
        if (await store.FindByIdAsync(userId, token) is null) return null;
        var limit = pagination.GetLimit(page.Limit);
        return PageResult.FromOffset(await chats.ListAsync(userId, page.Offset, limit + 1, token), limit, page.Offset);
    }

    public async Task<PageResult<ChatMessageResponse>?> GetMessagesAsync(Guid userId, Guid chatId, MessagePageRequest page, CancellationToken token)
    {
        if (userId != currentUser.UserId) return null;
        var limit = pagination.GetLimit(page.Limit);
        var messages = await chats.GetMessagesAsync(userId, chatId, page.GetBeforeId(), limit + 1, token);
        if (messages is null) return null;
        var links = await library.GetDocumentLinksAsync(messages, token);
        return PageResult.FromMessages(messages, limit, message => ChatService.ToResponse(message, links[message.Id]));
    }
    public async Task<DeleteAccountResult> DeleteAsync(Guid userId, string requestId, CancellationToken token)
    {
        ValidateAdministrationRequest(requestId);
        if (userId == Guid.Empty) throw new ArgumentException("Invalid account ID.", nameof(userId));
        if (userId == currentUser.UserId) return DeleteAccountResult.OwnAccount;
        await using var transaction = await store.BeginDeletionAsync(currentUser.UserId, token);
        var user = await store.FindForDeletionAsync(userId, token);
        if (user is null) return DeleteAccountResult.NotFound;
        if (user.Role == SystemRoles.SystemAdmin && !await store.OtherAdminExistsAsync(userId, token)) return DeleteAccountResult.LastAdministrator;
        if (await store.HasOwnedDocumentsAsync(userId, token)) return DeleteAccountResult.OwnedDocuments;
        if (await store.HasAuthoredConfigurationAsync(userId, token)) return DeleteAccountResult.AuthoredConfiguration;
        await store.DeleteAsync(currentUser.UserId, user, requestId, clock.GetUtcNow().UtcDateTime, token);
        await transaction.CommitAsync(token);
        return DeleteAccountResult.Deleted;
    }
}
