using doc_reader.Api.Middleware;
using doc_reader.Api.Errors;
using Microsoft.AspNetCore.Antiforgery;

namespace doc_reader.Api.Configuration;

public static class RequestPipeline
{
    public static void UseBackend(this WebApplication app)
    {
        // Resolve HTTPS and client IP before authentication, CSRF and rate limiting.
        app.UseForwardedHeaders();
        // Correlation must cover routing, authentication and all early rejections.
        app.UseMiddleware<RequestDiagnosticsMiddleware>();
        app.UseMiddleware<ApiExceptionMiddleware>();
        app.UseStatusCodePages(context => ApiErrors.WriteAsync(context.HttpContext, ApiErrors.ForStatus(context.HttpContext.Response.StatusCode)));
        app.UseRouting();

        // Authenticate before authorization and endpoint rate limits.
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        // Unsafe requests require the configured anti-forgery token.
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) &&
                !HttpMethods.IsOptions(context.Request.Method))
            {
                try { await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context); }
                catch (AntiforgeryValidationException)
                {
                    await ApiErrors.WriteAsync(context, ApiErrors.InvalidCsrfToken);
                    return;
                }
            }
            await next(context);
        });
    }
}
