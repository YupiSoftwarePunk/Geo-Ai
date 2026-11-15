using doc_reader.Application.Contracts;

namespace doc_reader.Tests;

// Isolates pre-existing service unit tests from infrastructure scheduling.
internal sealed class ImmediateInferenceExecutor : IInferenceExecutor
{
    public void ValidateIndexingConfiguration() { }
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken) => action(cancellationToken);
    public Task<T> ExecuteIndexingAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken) => action(cancellationToken);
    public async Task<T> ExecuteAfterAsync<T>(Guid chatId, Func<CancellationToken, ValueTask<IDisposable>> acquire,
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        using var lease = await acquire(cancellationToken);
        return await action(cancellationToken);
    }
}
