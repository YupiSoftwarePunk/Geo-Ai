using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using System.Security.Claims;

namespace doc_reader.Api.Middleware;

public sealed class RequestDiagnosticsMiddleware(RequestDelegate next, ILogger<RequestDiagnosticsMiddleware> logger)
{
    public const string HeaderName = "X-Request-ID";

    public async Task InvokeAsync(HttpContext context)
    {
        var supplied = context.Request.Headers[HeaderName];
        var requestId = supplied.Count == 1 && IsValid(supplied[0]) ? supplied[0]! : Guid.NewGuid().ToString("N");
        context.TraceIdentifier = requestId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = requestId;
            context.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["RequestId"] = requestId });
        try { await next(context); }
        finally
        {
            if (context.Response.StatusCode >= 500 && !context.RequestAborted.IsCancellationRequested)
            {
                var actor = Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id != Guid.Empty ? id : (Guid?)null;
                var entry = new AuditFailureEntry(Guid.NewGuid(), actor, requestId, DateTime.UtcNow);
                IAuditFailureBuffer? buffer = null;
                var buffered = false;
                try
                {
                    buffer = context.RequestServices.GetRequiredService<IAuditFailureBuffer>();
                    buffered = buffer.TryEnqueue(entry);
                }
                catch (Exception) { }
                try
                {
                    await using var auditScope = context.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
                    await auditScope.ServiceProvider.GetRequiredService<IAuditFailureWriter>().WriteEventAsync(entry, context.RequestAborted);
                    if (buffered) try { buffer!.Acknowledge(entry.Id); } catch (Exception) { }
                }
                catch (Exception)
                {
                    if (!buffered) try { logger.LogError(new EventId(9101), "Audit fallback unavailable."); } catch (Exception) { }
                }
            }
        }
    }

    private static bool IsValid(string? value) => value is { Length: > 0 and <= 64 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');
}
