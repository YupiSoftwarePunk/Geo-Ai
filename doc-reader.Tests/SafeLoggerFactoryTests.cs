using Microsoft.Extensions.Logging;
using doc_reader.Infrastructure.Logging;
using Xunit;

namespace doc_reader.Tests;

public sealed class SafeLoggerFactoryTests
{
    [Fact]
    public void AllRegisteredProvidersReceiveNoStateExceptionScopeOrCategory()
    {
        var first = new Sink(); var second = new Sink();
        using var inner = new LoggerFactory([first]);
        using var factory = new SafeLoggerFactory(inner);
        factory.AddProvider(second);
        var logger = factory.CreateLogger("SECRET_CATEGORY");
        using (logger.BeginScope(new Dictionary<string, object> { ["token"] = "SECRET_SCOPE" }))
            logger.LogError(new InvalidOperationException("SECRET_EXCEPTION"), "Password {Password}; dialog {Text}", "SECRET_PASSWORD", "SECRET_DIALOG");
        foreach (var sink in new[] { first, second })
        {
            Assert.NotEmpty(sink.Output);
            Assert.DoesNotContain("SECRET", string.Join("\n", sink.Output));
            Assert.Contains("details suppressed", string.Join("\n", sink.Output));
        }
    }
    [Fact]
    public void BrokenProviderCannotInterruptApplicationLogging()
    {
        using var factory = new SafeLoggerFactory(new LoggerFactory([new ThrowingProvider()]));
        var logger = factory.CreateLogger("contains-private-data");
        var error = Record.Exception(() => logger.LogError(new InvalidOperationException("SECRET"), "DIALOG_SECRET"));
        Assert.Null(error);
    }

    private sealed class ThrowingProvider : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => throw new InvalidOperationException("SECRET");
        public void Dispose() { }
    }

    private sealed class Sink : ILoggerProvider, ILogger
    {
        public List<string> Output { get; } = [];
        public ILogger CreateLogger(string categoryName) { Output.Add(categoryName); return this; }
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull { Output.Add(state.ToString()!); return null; }
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Output.Add(formatter(state, exception) + exception);
    }
}
