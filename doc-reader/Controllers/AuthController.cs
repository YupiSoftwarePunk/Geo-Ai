using doc_reader.Api.Errors;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Errors;
using System.Security.Claims;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace doc_reader.Api.Controllers;

[ApiController]
[Route("api/auth")]
[ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
public sealed class AuthController(AccountService accounts, ILogger<AuthController> logger) : ControllerBase
{
    [AllowAnonymous, HttpGet("csrf")]
    [EndpointSummary("Получить CSRF-токен и соответствующую cookie")]
    [ProducesResponseType<CsrfTokenResponse>(StatusCodes.Status200OK)]
    public ActionResult<CsrfTokenResponse> Csrf([FromServices] IAntiforgery antiforgery)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(new CsrfTokenResponse(antiforgery.GetAndStoreTokens(HttpContext).RequestToken));
    }

    [AllowAnonymous, HttpPost("login"), EnableRateLimiting("login")]
    [EndpointSummary("Войти и установить сессионную cookie")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<UserResponse>> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var login = await accounts.LoginAsync(request.Username, request.Password, cancellationToken, HttpContext.TraceIdentifier);
        if (login is null)
        {
            logger.LogInformation(new EventId(5002, "LocalLoginFailed"), "Local login failed. RequestId {RequestId}", HttpContext.TraceIdentifier);
            return ApiErrors.ToResult(HttpContext, ApiErrors.InvalidCredentials);
        }
        var user = login.User;
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role),
            new Claim("session_id", login.SessionId.ToString())
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity), new AuthenticationProperties { ExpiresUtc = login.ExpiresAtUtc });
        logger.LogInformation(new EventId(5001, "LocalLoginSucceeded"), "Local login succeeded. RequestId {RequestId}", HttpContext.TraceIdentifier);
        return Ok(user);
    }

    [Authorize, HttpGet("me")]
    [EndpointSummary("Получить текущего пользователя")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<UserResponse>> Me(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var user = await accounts.MeAsync(cancellationToken);
        return user is null ? ApiErrors.ToResult(HttpContext, ApiErrors.AuthenticationRequired) : Ok(user);
    }

    [Authorize, HttpPost("logout")]
    [EndpointSummary("Завершить текущую сессию")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        await accounts.LogoutAsync(cancellationToken, HttpContext.TraceIdentifier);
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        logger.LogInformation(new EventId(5003, "LocalLogout"), "Local logout completed. RequestId {RequestId}", HttpContext.TraceIdentifier);
        return NoContent();
    }
}
