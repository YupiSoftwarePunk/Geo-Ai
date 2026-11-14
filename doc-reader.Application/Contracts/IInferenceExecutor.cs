namespace doc_reader.Application.Contracts;

public interface IInferenceExecutor
{
    // A top-level operation owns admission; sequential nested RAG calls inherit its deadline.
    // Do not start independent parallel inference operations inside an admitted action.
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken);
    Task<T> ExecuteAfterAsync<T>(Guid chatId, Func<CancellationToken, ValueTask<IDisposable>> acquire,
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken);
}
