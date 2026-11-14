using doc_reader.Application.Contracts;

namespace doc_reader.Application.Services;

// Coordinates sends, renames and deletes across services inside one backend process.
// Entries live only while held or awaited.
internal sealed class ChatMessageLock : IChatOperationLock
{
    internal static ChatMessageLock Shared { get; } = new();

    private readonly object sync = new();
    private readonly Dictionary<Guid, Entry> entries = [];

    internal int ActiveChats
    {
        get { lock (sync) return entries.Count; }
    }

    public async ValueTask<IDisposable> AcquireAsync(Guid chatId, CancellationToken token)
    {
        Entry entry;
        lock (sync)
        {
            if (!entries.TryGetValue(chatId, out entry!))
                entries.Add(chatId, entry = new Entry());
            // Include waiters so the holder cannot dispose their semaphore.
            entry.References++;
        }
        try
        {
            await entry.Semaphore.WaitAsync(token);
            return new Lease(this, chatId, entry);
        }
        catch
        {
            Release(chatId, entry, acquired: false);
            throw;
        }
    }

    public Task ValidateAsync(Guid chatId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    private void Release(Guid chatId, Entry entry, bool acquired)
    {
        lock (sync)
        {
            if (acquired) entry.Semaphore.Release();
            if (--entry.References != 0) return;
            entries.Remove(chatId);
            entry.Semaphore.Dispose();
        }
    }

    private sealed class Entry
    {
        internal readonly SemaphoreSlim Semaphore = new(1, 1);
        internal int References;
    }

    private sealed class Lease(ChatMessageLock owner, Guid chatId, Entry entry) : IDisposable
    {
        private ChatMessageLock? coordinator = owner;
        public void Dispose() => Interlocked.Exchange(ref coordinator, null)?.Release(chatId, entry, acquired: true);
    }
}
