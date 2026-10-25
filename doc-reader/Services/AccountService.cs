using System.Security.Claims;
using System.Text.RegularExpressions;
using doc_reader.Contracts;
using doc_reader.Data;
using doc_reader.Data.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Services;

public sealed class AccountService(ChatDbContext database, IPasswordHasher<AppUser> passwords)
{
    public static UserResponse ToResponse(AppUser user) => new(user.Id, user.Username, user.Role, user.CreatedAtUtc);

    public AppUser CreateUser(string username, string password, string role)
    {
        var user = new AppUser { Username = username, NormalizedUsername = username.ToUpperInvariant(), Role = role };
        user.PasswordHash = passwords.HashPassword(user, password);
        database.Users.Add(user);
        return user;
    }

    public async Task BootstrapAsync(IConfiguration configuration)
    {
        if (await database.Users.AnyAsync()) return;
        await using var transaction = await database.Database.BeginTransactionAsync();
        var username = configuration["INITIAL_ADMIN_USERNAME"] ?? "admin";
        var password = configuration["INITIAL_ADMIN_PASSWORD"];
        if (!Regex.IsMatch(username, @"\A[a-zA-Z0-9_.-]{3,100}\z") || password is null || password.Length is < 12 or > 128)
            throw new ApplicationConfigurationException("For the first launch, configure INITIAL_ADMIN_USERNAME (3–100 ASCII letters, digits, dots, underscores or hyphens) and INITIAL_ADMIN_PASSWORD (12–128 characters). No default password is provided.");
        var admin = CreateUser(username, password, "admin");
        // Existing anonymous chats are preserved and assigned to the initial admin.
        await database.SaveChangesAsync();
        await database.Chats.Where(chat => chat.UserId == null)
            .ExecuteUpdateAsync(updates => updates.SetProperty(chat => chat.UserId, admin.Id));
        await transaction.CommitAsync();
    }

    public async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        if (!Guid.TryParse(context.Principal?.FindFirstValue("session_id"), out var sessionId) ||
            !Guid.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            context.RejectPrincipal();
            return;
        }
        var valid = await database.AuthSessions.AsNoTracking().AnyAsync(session =>
            session.Id == sessionId && session.UserId == userId && session.ExpiresAtUtc > DateTime.UtcNow,
            context.HttpContext.RequestAborted);
        var user = valid ? await database.Users.FindAsync([userId], context.HttpContext.RequestAborted) : null;
        if (user is null || user.Role != context.Principal!.FindFirstValue(ClaimTypes.Role))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }
}
