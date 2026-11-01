using doc_reader.Application.Contracts;

namespace doc_reader.Tests;

// Isolates pre-existing service unit tests from infrastructure scheduling.
internal sealed class ImmediateInferenceExecutor : IInferenceExecutor
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken) => action(cancellationToken);
}
