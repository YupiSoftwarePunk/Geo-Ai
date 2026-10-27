using Microsoft.Extensions.Logging.Abstractions;
using doc_reader.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace doc_reader.Tests;

public sealed class RequestScopeTests
{
    [Fact]
    public async Task ValidIdIsAvailableToDownstreamCodeAndLoggingScope()
    {
        var logger = new ScopeLogger();
        var context = new DefaultHttpContext();
        var id = new string('a', 64);
        context.Request.Headers[RequestDiagnosticsMiddleware.HeaderName] = id;
        var middleware = new RequestDiagnosticsMiddleware(http =>
        {
            Assert.Equal(id, http.TraceIdentifier);
            Assert.Equal(id, logger.ActiveScope!["RequestId"]);
            return Task.CompletedTask;
        }, logger);
        await middleware.InvokeAsync(context);
        Assert.Null(logger.ActiveScope);
    }

    [Fact]
    public async Task AbortedRequestIsNotConvertedToInternalServerError()
    {
        var logger = new ScopeLogger();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var context = new DefaultHttpContext { RequestAborted = cancellation.Token };
        var middleware = new RequestDiagnosticsMiddleware(_ => throw new OperationCanceledException(cancellation.Token), logger);
        await Assert.ThrowsAsync<OperationCanceledException>(() => middleware.InvokeAsync(context));
        Assert.Equal(0, logger.LogCalls);
        Assert.Null(logger.ActiveScope);
    }

    [Fact]
    public async Task ExceptionBoundaryDoesNotTurnClientCancellationInto500()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var context = new DefaultHttpContext { RequestAborted = cancellation.Token };
        var middleware = new ApiExceptionMiddleware(_ => throw new OperationCanceledException(cancellation.Token),
            NullLogger<ApiExceptionMiddleware>.Instance);
        await Assert.ThrowsAsync<OperationCanceledException>(() => middleware.InvokeAsync(context));
        Assert.Equal(200, context.Response.StatusCode);
    }
    private sealed class ScopeLogger : ILogger<RequestDiagnosticsMiddleware>
    {
        public Dictionary<string, object>? ActiveScope;
        public int LogCalls;
        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            ActiveScope = Assert.IsType<Dictionary<string, object>>(state);
            return new Scope(this);
        }
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => LogCalls++;
        private sealed class Scope(ScopeLogger owner) : IDisposable
        {
            public void Dispose() => owner.ActiveScope = null;
        }
    }
}
