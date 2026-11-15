namespace doc_reader.Application.Contracts;

public interface IInferenceExecutor
{
    // A top-level operation owns admission; sequential nested RAG calls inherit its deadline.
    // Do not start independent parallel inference operations inside an admitted action.
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken);
    // Production executor may reserve capacity for interactive calls; test executors
    // can use the ordinary path when no independent admission is needed.
    Task<T> ExecuteIndexingAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken) =>
        ExecuteAsync(action, cancellationToken);
    Task<T> ExecuteAfterAsync<T>(Guid chatId, Func<CancellationToken, ValueTask<IDisposable>> acquire,
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken);
}
