namespace doc_reader.Application.Contracts;

public interface IStoreTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken token);
}
