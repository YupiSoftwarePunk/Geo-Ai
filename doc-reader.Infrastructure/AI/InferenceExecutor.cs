using System.Threading.RateLimiting;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.AI;

internal sealed class InferenceExecutor : IInferenceExecutor, IDisposable
{
    private readonly ConcurrencyLimiter _limiter;
    private readonly InferenceRequestLimits _limits;
    private readonly TimeProvider _clock;
    private readonly IRuntimeSettings? _settings;
    private readonly AsyncLocal<ExecutionScope?> _current = new();

    internal InferenceExecutor(InferenceRequestLimits limits, TimeProvider? clock = null, IRuntimeSettings? settings = null)
    {
        limits.Validate();
        _limits = limits;
        _clock = clock ?? TimeProvider.System;
        _settings = settings;
        _limiter = new(new ConcurrencyLimiterOptions
        {
            PermitLimit = limits.MaxConcurrentRequests,
            QueueLimit = limits.QueueCapacity,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
    }

    internal long QueuedRequests => _limiter.GetStatistics()?.CurrentQueuedCount ?? 0;

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Application admission and nested RAG share one slot and one deadline.
        if (_current.Value is { Active: true } parent)
        {
            using var nested = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, parent.Token);
            return await action(nested.Token);
        }

        var current = _settings is null ? null : await _settings.ReadAsync(cancellationToken);
        var timeout = current?.ModelTimeoutSeconds is int seconds ? TimeSpan.FromSeconds(seconds) : _limits.RequestTimeout;
        using var deadline = new CancellationTokenSource(timeout, _clock);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        using var queueTimeout = new CancellationTokenSource(_limits.QueueTimeout, _clock);
        using var queue = CancellationTokenSource.CreateLinkedTokenSource(request.Token, queueTimeout.Token);
        RateLimitLease lease;
        try { lease = await _limiter.AcquireAsync(1, queue.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InferenceTimeoutException(deadline.IsCancellationRequested ? InferenceTimeoutStage.Request : InferenceTimeoutStage.Queue);
        }
        using (lease)
        {
            if (!lease.IsAcquired) throw new InferenceOverloadedException();
            var scope = new ExecutionScope(request.Token);
            var previous = _current.Value;
            _current.Value = scope;
            try
            {
                request.Token.ThrowIfCancellationRequested();
                var result = await action(request.Token);
                request.Token.ThrowIfCancellationRequested();
                return result;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InferenceTimeoutException(deadline.IsCancellationRequested ? InferenceTimeoutStage.Request : InferenceTimeoutStage.Runtime);
            }
            finally { scope.Active = false; _current.Value = previous; }
        }
    }

    public void Dispose() => _limiter.Dispose();

    private sealed class ExecutionScope(CancellationToken token)
    {
        internal CancellationToken Token { get; } = token;
        internal volatile bool Active = true;
    }
}
