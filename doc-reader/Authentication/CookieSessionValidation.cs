using System.Security.Claims;
using doc_reader.Api.Controllers;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace doc_reader.Api.Authentication;

public static class CookieSessionValidation
{
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        // Anonymous probes must remain available even if a browser sends a cookie and the database is down.
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.AsType() == typeof(HealthController)) return;
        if (!Guid.TryParse(context.Principal?.FindFirstValue("session_id"), out var sessionId) ||
            !Guid.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            context.RejectPrincipal();
            return;
        }
        var accounts = context.HttpContext.RequestServices.GetRequiredService<AccountService>();
        if (!await accounts.ValidateSessionAsync(userId, sessionId, context.Principal!.FindFirstValue(ClaimTypes.Role), context.HttpContext.RequestAborted))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }
}
