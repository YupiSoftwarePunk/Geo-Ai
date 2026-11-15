namespace doc_reader.Application.Contracts;

public interface IInferenceExecutor
{
    // Call before claiming or mutating an indexing job; throws if no safe quota exists.
    void ValidateIndexingConfiguration();
    // A top-level operation owns admission; sequential nested RAG calls inherit its deadline.
    // Do not start independent parallel inference operations inside an admitted action.
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken);
    // Indexing has its own admission as well as the shared inference limit.
    Task<T> ExecuteIndexingAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken);
    Task<T> ExecuteAfterAsync<T>(Guid chatId, Func<CancellationToken, ValueTask<IDisposable>> acquire,
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken);
}
