using System.Threading.RateLimiting;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.AI;

internal sealed class InferenceExecutor : IInferenceExecutor, IDisposable
{
    private readonly ConcurrencyLimiter _limiter;
    private readonly ConcurrencyLimiter? _indexLimiter;
    private readonly InferenceRequestLimits _limits;
    private readonly TimeProvider _clock;
    private readonly IRuntimeSettings? _settings;
    private readonly AsyncLocal<ExecutionScope?> _current = new();
    private readonly object _chatSync = new();
    private readonly Dictionary<Guid, int> _chatAdmissions = [];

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
        if (limits.MaxConcurrentIndexingRequests is int indexing)
            _indexLimiter = new(new ConcurrencyLimiterOptions
            {
                PermitLimit = indexing,
                QueueLimit = limits.QueueCapacity,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            });
    }

    internal long QueuedRequests => _limiter.GetStatistics()?.CurrentQueuedCount ?? 0;

    public void ValidateIndexingConfiguration()
    {
        if (_indexLimiter is null) throw new FeatureNotConfiguredException();
    }

    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken) =>
        ExecuteCoreAsync(null, action, cancellationToken, indexing: false);

    public Task<T> ExecuteIndexingAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken) =>
        ExecuteCoreAsync(null, action, cancellationToken, indexing: true);

    public async Task<T> ExecuteAfterAsync<T>(Guid chatId, Func<CancellationToken, ValueTask<IDisposable>> acquire,
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (chatId == Guid.Empty) throw new ArgumentException("Invalid chat id.", nameof(chatId));
        lock (_chatSync)
        {
            _chatAdmissions.TryGetValue(chatId, out var count);
            if ((long)count >= (long)_limits.QueueCapacity + 1) throw new InferenceOverloadedException();
            _chatAdmissions[chatId] = count + 1;
        }
        try { return await ExecuteCoreAsync(acquire, action, cancellationToken, indexing: false); }
        finally
        {
            lock (_chatSync)
            {
                var remaining = _chatAdmissions[chatId] - 1;
                if (remaining == 0) _chatAdmissions.Remove(chatId);
                else _chatAdmissions[chatId] = remaining;
            }
        }
    }

    private async Task<T> ExecuteCoreAsync<T>(Func<CancellationToken, ValueTask<IDisposable>>? acquire,
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken, bool indexing)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (indexing) ValidateIndexingConfiguration();
        // Application admission and nested RAG share one slot and one deadline.
        if (_current.Value is { Active: true } parent)
        {
            if (indexing && !parent.Indexing) throw new InvalidOperationException("Indexing cannot bypass its admission quota inside an interactive request.");
            using var nested = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, parent.Token);
            using var nestedLease = acquire is null ? null : await acquire(nested.Token);
            return await action(nested.Token);
        }

        var current = _settings is null ? null : await _settings.ReadAsync(cancellationToken);
        var timeout = current?.ModelTimeoutSeconds is int seconds ? TimeSpan.FromSeconds(seconds) : _limits.RequestTimeout;
        using var deadline = new CancellationTokenSource(timeout, _clock);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        using var queueTimeout = new CancellationTokenSource(_limits.QueueTimeout, _clock);
        using var queue = CancellationTokenSource.CreateLinkedTokenSource(request.Token, queueTimeout.Token);
        IDisposable? preparation = null;
        RateLimitLease? indexLease = null;
        RateLimitLease lease;
        try
        {
            if (acquire is not null) preparation = await acquire(queue.Token);
            if (indexing && _indexLimiter is not null)
            {
                indexLease = await _indexLimiter.AcquireAsync(1, queue.Token);
                if (!indexLease.IsAcquired) throw new InferenceOverloadedException();
            }
            lease = await _limiter.AcquireAsync(1, queue.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            preparation?.Dispose();
            indexLease?.Dispose();
            throw new InferenceTimeoutException(deadline.IsCancellationRequested ? InferenceTimeoutStage.Request : InferenceTimeoutStage.Queue);
        }
        catch { preparation?.Dispose(); indexLease?.Dispose(); throw; }
        using (preparation)
        using (indexLease)
        using (lease)
        {
            if (!lease.IsAcquired) throw new InferenceOverloadedException();
            var scope = new ExecutionScope(request.Token, indexing);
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

    public void Dispose() { _indexLimiter?.Dispose(); _limiter.Dispose(); }

    private sealed class ExecutionScope(CancellationToken token, bool indexing)
    {
        internal CancellationToken Token { get; } = token;
        internal bool Indexing { get; } = indexing;
        internal volatile bool Active = true;
    }
}
