using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace doc_reader.Infrastructure.Logging;

// Never forward arbitrary state, exception objects, formatters, scope contents or
// dynamically supplied categories to providers. Providers registered later via
// AddProvider are also behind this factory.
public sealed class SafeLoggerFactory(ILoggerFactory inner) : ILoggerFactory
{
    public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);
    public ILogger CreateLogger(string categoryName)
    {
        try { return new SafeLogger(inner.CreateLogger("Backend")); }
        catch (Exception) { return NullLogger.Instance; }
    }
    public void Dispose() => inner.Dispose();

    private sealed class SafeLogger(ILogger inner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NoScope.Instance;
        public bool IsEnabled(LogLevel logLevel)
        {
            try { return inner.IsEnabled(logLevel); }
            catch (Exception) { return false; }
        }
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var safeMessage = eventId.Id switch
            {
                5001 => "Local login succeeded.",
                5002 => "Local login failed.",
                5003 => "Local logout completed.",
                9101 => "Audit fallback unavailable; an event was not retained.",
                9102 => "Audit fallback event is pending retry.",
                9103 => "Audit fallback events remain in memory at shutdown.",
                _ => "Backend event; details suppressed."
            };
            // A failing third-party sink must never fail a request or leak its exception.
            try { inner.Log(logLevel, new EventId(eventId.Id), safeMessage, null, static (message, _) => message); }
            catch (Exception) { }
        }
    }
    private sealed class NoScope : IDisposable
    {
        public static readonly NoScope Instance = new();
        public void Dispose() { }
    }
}
