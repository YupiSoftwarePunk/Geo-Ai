using doc_reader.Infrastructure.Diagnostics;
using Microsoft.AspNetCore.Antiforgery;

namespace doc_reader.Infrastructure.Hosting;

public static class BackendPipeline
{
    public static void UseBackend(this WebApplication app)
    {
        // Correlation must cover routing, authentication and all early rejections.
        app.UseMiddleware<RequestDiagnosticsMiddleware>();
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
                    context.Response.StatusCode = 400;
                    await context.Response.WriteAsJsonAsync(new { error = "Недействительный токен защиты запроса. Обновите страницу.", requestId = context.TraceIdentifier });
                    return;
                }
            }
            await next(context);
        });
    }
}
