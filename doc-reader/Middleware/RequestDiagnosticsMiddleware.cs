using doc_reader.Application.Contracts;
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
                try
                {
                    await using var auditScope = context.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
                    var writer = auditScope.ServiceProvider.GetRequiredService<IAuditFailureWriter>();
                    var actor = Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id != Guid.Empty ? id : (Guid?)null;
                    await writer.WriteAsync(actor, requestId, context.RequestAborted);
                }
                catch (Exception auditError) when (auditError is not OperationCanceledException)
                {
                    logger.LogError("Could not persist system failure audit: {ExceptionType}.", auditError.GetType().Name);
                }
            }
        }
    }

    private static bool IsValid(string? value) => value is { Length: > 0 and <= 64 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');
}
