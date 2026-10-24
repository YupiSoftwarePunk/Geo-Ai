namespace doc_reader.Infrastructure.Diagnostics;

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
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // A disconnected client is not an internal server error.
            throw;
        }
        catch (Exception exception) when (!context.Response.HasStarted)
        {
            logger.LogError("Request failed with {ExceptionType}.", exception.GetType().Name);
            context.Response.Clear();
            await Results.Problem(statusCode: 500, title: "Не удалось выполнить запрос.",
                extensions: new Dictionary<string, object?> { ["requestId"] = requestId }).ExecuteAsync(context);
        }
    }

    private static bool IsValid(string? value) => value is { Length: > 0 and <= 64 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');
}
