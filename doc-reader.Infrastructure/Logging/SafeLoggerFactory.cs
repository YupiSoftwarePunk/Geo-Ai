using Microsoft.Extensions.Logging;

namespace doc_reader.Infrastructure.Logging;

// Never forward arbitrary state, exception objects, formatters, scope contents or
// dynamically supplied categories to providers. Providers registered later via
// AddProvider are also behind this factory.
public sealed class SafeLoggerFactory(ILoggerFactory inner) : ILoggerFactory
{
    public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);
    public ILogger CreateLogger(string categoryName) => new SafeLogger(inner.CreateLogger("Backend"));
    public void Dispose() => inner.Dispose();

    private sealed class SafeLogger(ILogger inner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NoScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!inner.IsEnabled(logLevel)) return;
            var safeMessage = eventId.Id switch
            {
                5001 => "Local login succeeded.",
                5002 => "Local login failed.",
                5003 => "Local logout completed.",
                _ => "Backend event; details suppressed."
            };
            inner.Log(logLevel, new EventId(eventId.Id), safeMessage, null, static (message, _) => message);
        }
    }
    private sealed class NoScope : IDisposable
    {
        public static readonly NoScope Instance = new();
        public void Dispose() { }
    }
}
