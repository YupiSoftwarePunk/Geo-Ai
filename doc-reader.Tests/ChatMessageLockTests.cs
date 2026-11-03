using doc_reader.Application.Services;
using Xunit;

namespace doc_reader.Tests;

[CollectionDefinition("Chat message lock scheduling", DisableParallelization = true)]
public sealed class ChatMessageLockSchedulingCollection { }

// Isolate the stress test's scheduler budget from unrelated concurrent test collections.
[Collection("Chat message lock scheduling")]
public sealed class ChatMessageLockTests
{
    [Fact]
    public async Task CompletedRequestsDoNotRetainChatIds()
    {
        var locks = new ChatMessageLock();
        for (var index = 0; index < 1000; index++)
        {
            using (await locks.AcquireAsync(Guid.NewGuid(), default))
                Assert.Equal(1, locks.ActiveChats);
            Assert.Equal(0, locks.ActiveChats);
        }
    }

    [Fact]
    public async Task CancelledWaiterDoesNotReleaseHolderOrDiscardOtherWaiters()
    {
        var locks = new ChatMessageLock();
        var chatId = Guid.NewGuid();
        using var holder = await locks.AcquireAsync(chatId, default);
        using var cancellation = new CancellationTokenSource();
        var cancelled = locks.AcquireAsync(chatId, cancellation.Token).AsTask();
        var survivor = locks.AcquireAsync(chatId, default).AsTask();
        Assert.False(cancelled.IsCompleted);
        Assert.False(survivor.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(1, locks.ActiveChats);
        Assert.False(survivor.IsCompleted);
        holder.Dispose();
        using (await survivor.WaitAsync(TimeSpan.FromSeconds(10)))
            Assert.Equal(1, locks.ActiveChats);
        Assert.Equal(0, locks.ActiveChats);
    }

    [Fact]
    public async Task CancellationBeforeAcquiringDoesNotRetainEntry()
    {
        var locks = new ChatMessageLock();
        var chatId = Guid.NewGuid();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            locks.AcquireAsync(chatId, new CancellationToken(canceled: true)).AsTask());
        Assert.Equal(0, locks.ActiveChats);
        using (await locks.AcquireAsync(chatId, default)) { }
        Assert.Equal(0, locks.ActiveChats);
    }

    [Fact]
    public async Task DifferentChatsCanProceedTogetherAndLeaseCanBeDisposedTwice()
    {
        var locks = new ChatMessageLock();
        using var first = await locks.AcquireAsync(Guid.NewGuid(), default);
        using (await locks.AcquireAsync(Guid.NewGuid(), default).AsTask().WaitAsync(TimeSpan.FromSeconds(10)))
            Assert.Equal(2, locks.ActiveChats);
        Assert.Equal(1, locks.ActiveChats);
        Parallel.For(0, 10, _ => first.Dispose());
        Assert.Equal(0, locks.ActiveChats);
    }

    [Fact]
    public async Task ConcurrentRequestsForSameChatNeverOverlapAndReleaseEntries()
    {
        var locks = new ChatMessageLock();
        var chatId = Guid.NewGuid();
        var active = 0;
        var overlaps = 0;
        var tasks = Enumerable.Range(0, 300).Select(async _ =>
        {
            using (await locks.AcquireAsync(chatId, default))
            {
                if (Interlocked.Increment(ref active) != 1) Interlocked.Increment(ref overlaps);
                try { await Task.Yield(); }
                finally { Interlocked.Decrement(ref active); }
            }
        });
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, overlaps);
        Assert.Equal(0, locks.ActiveChats);
    }
}
