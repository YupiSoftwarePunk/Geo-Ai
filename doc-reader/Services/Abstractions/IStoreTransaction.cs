namespace doc_reader.Services.Abstractions;

public interface IStoreTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken token);
}
