using doc_reader.Application.Exceptions;
using doc_reader.Api.Errors;

namespace doc_reader.Api.Middleware;

public sealed class ApiExceptionMiddleware(RequestDelegate next, ILogger<ApiExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try { await next(context); }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { throw; }
        catch (Exception exception) when (!context.Response.HasStarted)
        {
            // Exception text can contain credentials or provider input. Log only its type in this HTTP boundary.
            logger.LogError("Request failed with {ExceptionType}.", exception.GetType().Name);
            context.Response.Clear();
            var error = exception is FeatureNotConfiguredException ? ApiErrors.FeatureNotConfigured :
                exception is ContextLimitExceededException ? ApiErrors.ContextLimitExceeded :
                exception is ChatExportTooLargeException ? ApiErrors.RequestTooLarge :
                exception is doc_reader.Application.Exceptions.DocumentTooLargeException ? ApiErrors.DocumentTooLarge :
                exception is KeyNotFoundException ? ApiErrors.NotFound :
                exception is AccessStateConflictException ? ApiErrors.Conflict :
                doc_reader.Infrastructure.Persistence.PersistenceErrors.IsReferenceConflict(exception) ? ApiErrors.Conflict :
                exception is doc_reader.Application.Exceptions.ResourceAccessDeniedException ? ApiErrors.AccessDenied : exception is BadHttpRequestException badRequest
                ? ApiErrors.ForStatus(badRequest.StatusCode) : ApiErrors.InternalError;
            await ApiErrors.WriteAsync(context, error);
        }
    }
}
