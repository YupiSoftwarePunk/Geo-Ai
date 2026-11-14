namespace doc_reader.Application.Contracts;

// A lease serializes mutating operations for one chat. ValidateAsync must fail
// if the backend can no longer prove that its lease is held.
public interface IChatOperationLock
{
    ValueTask<IDisposable> AcquireAsync(Guid chatId, CancellationToken token);
    Task ValidateAsync(Guid chatId, CancellationToken token);
}
