using System.Security.Claims;
using doc_reader.Contracts;
using doc_reader.Data;
using doc_reader.Data.Entities;
using doc_reader.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(ChatDbContext database, IPasswordHasher<AppUser> passwords) : ControllerBase
{
    [AllowAnonymous, HttpGet("csrf")]
    public IActionResult Csrf([FromServices] IAntiforgery antiforgery)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(new { token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken });
    }

    [AllowAnonymous, HttpPost("login"), EnableRateLimiting("login")]
    public async Task<ActionResult<UserResponse>> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var normalized = request.Username.Trim().ToUpperInvariant();
        var user = await database.Users.SingleOrDefaultAsync(item => item.NormalizedUsername == normalized, cancellationToken);
        if (user is null || user.LockoutEndUtc > DateTime.UtcNow)
            return Unauthorized(new { error = "Неверный логин или пароль, либо вход временно заблокирован." });
        var verification = passwords.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (verification == PasswordVerificationResult.Failed)
        {
            user.FailedLoginAttempts++;
            if (user.FailedLoginAttempts >= 5)
            {
                user.LockoutEndUtc = DateTime.UtcNow.AddMinutes(5);
                user.FailedLoginAttempts = 0;
            }
            await database.SaveChangesAsync(cancellationToken);
            return Unauthorized(new { error = "Неверный логин или пароль, либо вход временно заблокирован." });
        }
        user.FailedLoginAttempts = 0;
        user.LockoutEndUtc = null;
        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = passwords.HashPassword(user, request.Password);
        var expiry = DateTime.UtcNow.AddHours(8);
        var session = new AuthSession { UserId = user.Id, ExpiresAtUtc = expiry };
        database.AuthSessions.Add(session);
        await database.SaveChangesAsync(cancellationToken);
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role),
            new Claim("session_id", session.Id.ToString())
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity), new AuthenticationProperties { ExpiresUtc = expiry });
        return Ok(AccountService.ToResponse(user));
    }

    [Authorize, HttpGet("me")]
    public async Task<ActionResult<UserResponse>> Me(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var user = await database.Users.FindAsync([Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!)], cancellationToken);
        return Ok(AccountService.ToResponse(user!));
    }

    [Authorize, HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var sessionId = Guid.Parse(User.FindFirstValue("session_id")!);
        await database.AuthSessions.Where(session => session.Id == sessionId).ExecuteDeleteAsync(cancellationToken);
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return NoContent();
    }
}
