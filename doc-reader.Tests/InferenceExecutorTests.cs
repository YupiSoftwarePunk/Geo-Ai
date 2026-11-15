using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class InferenceExecutorTests
{
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task IndexingWithoutExplicitReservedCapacityFailsClosed()
    {
        using var executor = new InferenceExecutor(InferenceRequestLimits.Default);
        var called = false;
        await Assert.ThrowsAsync<FeatureNotConfiguredException>(() => executor.ExecuteIndexingAsync(_ => { called = true; return Task.FromResult(1); }, default));
        Assert.False(called);
        Assert.Equal(2, await executor.ExecuteAsync(_ => Task.FromResult(2), default));
    }

    [Fact]
    public async Task IndexingQuotaLeavesInteractiveCapacityAndCanceledWaitersReleaseTheirPlace()
    {
        var limits = InferenceRequestLimits.Default with
        { MaxConcurrentRequests = 2, MaxConcurrentIndexingRequests = 1, QueueCapacity = 2 };
        using var executor = new InferenceExecutor(limits);
        var entered = Signal(); var release = Signal();
        var first = executor.ExecuteIndexingAsync(async token => { entered.TrySetResult(); await release.Task.WaitAsync(token); return 1; }, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var canceled = new CancellationTokenSource();
        var calls = 0;
        var waiting = executor.ExecuteIndexingAsync(_ => { calls++; return Task.FromResult(2); }, canceled.Token);
        Assert.False(waiting.IsCompleted);
        Assert.Equal(3, await executor.ExecuteAsync(_ => Task.FromResult(3), default).WaitAsync(TimeSpan.FromSeconds(5)));
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(0, calls);
        release.TrySetResult();
        Assert.Equal(1, await first);
        Assert.Equal(4, await executor.ExecuteIndexingAsync(_ => Task.FromResult(4), default));
    }

    [Fact]
    public async Task IndexingCannotBypassQuotaByNestingWithinInteractiveAdmission()
    {
        using var executor = new InferenceExecutor(InferenceRequestLimits.Default with
        { MaxConcurrentRequests = 2, MaxConcurrentIndexingRequests = 1 });
        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(
            token => executor.ExecuteIndexingAsync(_ => Task.FromResult(1), token), default));
    }

    [Theory]
    [InlineData("1", "1")]
    [InlineData("2", "2")]
    [InlineData("2", "3")]
    [InlineData("2", "0")]
    public void IndexingQuotaRequiresCapacityReservedForInteractiveWork(string global, string indexing)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["INFERENCE_MAX_CONCURRENT_REQUESTS"] = global,
            ["INFERENCE_MAX_CONCURRENT_INDEXING_REQUESTS"] = indexing
        }).Build();
        Assert.Throws<ApplicationConfigurationException>(() => InferenceRequestLimits.Read(config));
    }

    [Fact]
    public async Task QueueIsBoundedAndFifoAndRecoversAfterFault()
    {
        using var executor = new InferenceExecutor(InferenceRequestLimits.Default with { QueueCapacity = 2 });
        var release = Signal();
        var first = executor.ExecuteAsync(async token => { await release.Task.WaitAsync(token); return 1; }, default);
        var order = new List<int>();
        var second = executor.ExecuteAsync<int>(_ => { order.Add(2); throw new InvalidOperationException("synthetic failure"); }, default);
        var third = executor.ExecuteAsync(_ => { order.Add(3); return Task.FromResult(3); }, default);
        Assert.Equal(2, executor.QueuedRequests);
        await Assert.ThrowsAsync<InferenceOverloadedException>(() => executor.ExecuteAsync(_ => Task.FromResult(4), default));
        release.TrySetResult();
        Assert.Equal(1, await first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second);
        Assert.Equal(3, await third);
        Assert.Equal(new[] { 2, 3 }, order);
        Assert.Equal(5, await executor.ExecuteAsync(_ => Task.FromResult(5), default));
        Assert.Equal(0, executor.QueuedRequests);
    }

    [Fact]
    public async Task CancelingWaiterRemovesItWithoutExecutingAndFreesQueuePlace()
    {
        using var executor = new InferenceExecutor(InferenceRequestLimits.Default with { QueueCapacity = 1 });
        var release = Signal();
        var first = executor.ExecuteAsync(async token => { await release.Task.WaitAsync(token); return 1; }, default);
        using var canceled = new CancellationTokenSource();
        var calls = 0;
        var second = executor.ExecuteAsync(_ => { calls++; return Task.FromResult(2); }, canceled.Token);
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.Equal(0, calls);
        var third = executor.ExecuteAsync(_ => Task.FromResult(3), default);
        Assert.Equal(1, executor.QueuedRequests);
        release.TrySetResult();
        await first;
        Assert.Equal(3, await third);
    }

    [Fact]
    public async Task CancelingRunningRequestReleasesPermitWithoutBecomingTimeout()
    {
        using var executor = new InferenceExecutor(InferenceRequestLimits.Default with { QueueCapacity = 0 });
        using var canceled = new CancellationTokenSource();
        var first = executor.ExecuteAsync(async token => { await Task.Delay(Timeout.Infinite, token); return 1; }, canceled.Token);
        await Assert.ThrowsAsync<InferenceOverloadedException>(() => executor.ExecuteAsync(_ => Task.FromResult(2), default));
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(3, await executor.ExecuteAsync(_ => Task.FromResult(3), default));
    }

    [Fact]
    public async Task QueueTimeoutDoesNotExecuteWorkOrLeakQueueCapacity()
    {
        var clock = new ManualInferenceClock();
        using var executor = new InferenceExecutor(new(1, 1, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)), clock);
        var release = Signal();
        var first = executor.ExecuteAsync(async token => { await release.Task.WaitAsync(token); return 1; }, default);
        var calls = 0;
        var waiting = executor.ExecuteAsync(_ => { calls++; return Task.FromResult(2); }, default);
        clock.Advance(TimeSpan.FromSeconds(3));
        var error = await Assert.ThrowsAsync<InferenceTimeoutException>(() => waiting);
        Assert.Equal(InferenceTimeoutStage.Queue, error.Stage);
        Assert.Equal(0, calls);
        Assert.Equal(0, executor.QueuedRequests);
        release.TrySetResult();
        await first;
        Assert.Equal(3, await executor.ExecuteAsync(_ => Task.FromResult(3), default));
    }

    [Fact]
    public async Task DeadlineIncludesQueueTimeAndIsNotResetByNestedCalls()
    {
        var clock = new ManualInferenceClock();
        using var executor = new InferenceExecutor(new(1, 1, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(10)), clock);
        var release = Signal();
        var entered = Signal();
        var first = executor.ExecuteAsync(async token => { await release.Task.WaitAsync(token); return 1; }, default);
        var second = executor.ExecuteAsync(token => executor.ExecuteAsync(async nested =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, nested);
            return 2;
        }, token), default);
        clock.Advance(TimeSpan.FromSeconds(6));
        release.TrySetResult();
        await first;
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(5));
        var error = await Assert.ThrowsAsync<InferenceTimeoutException>(() => second);
        Assert.Equal(InferenceTimeoutStage.Request, error.Stage);
        Assert.Equal(3, await executor.ExecuteAsync(_ => Task.FromResult(3), default));
    }

    [Fact]
    public async Task RuntimeTimeoutIsDistinctAndLateSuccessIsDiscarded()
    {
        var clock = new ManualInferenceClock();
        using var executor = new InferenceExecutor(new(1, 0, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10)), clock);
        var runtime = await Assert.ThrowsAsync<InferenceTimeoutException>(() => executor.ExecuteAsync(
            _ => Task.FromCanceled<int>(new CancellationToken(true)), default));
        Assert.Equal(InferenceTimeoutStage.Runtime, runtime.Stage);
        var release = Signal();
        var late = executor.ExecuteAsync(async _ => { await release.Task; return "late answer"; }, default);
        clock.Advance(TimeSpan.FromSeconds(11));
        // Work that ignores cancellation still holds its slot; do not oversubscribe the runtime.
        await Assert.ThrowsAsync<InferenceOverloadedException>(() => executor.ExecuteAsync(_ => Task.FromResult(2), default));
        release.TrySetResult();
        var error = await Assert.ThrowsAsync<InferenceTimeoutException>(() => late);
        Assert.Equal(InferenceTimeoutStage.Request, error.Stage);
        Assert.Equal(3, await executor.ExecuteAsync(_ => Task.FromResult(3), default));
    }

    [Theory]
    [InlineData("INFERENCE_MAX_CONCURRENT_REQUESTS", "0")]
    [InlineData("INFERENCE_QUEUE_CAPACITY", "-1")]
    [InlineData("INFERENCE_QUEUE_TIMEOUT_SECONDS", "0")]
    [InlineData("INFERENCE_DEADLINE_SECONDS", "infinite")]
    [InlineData("INFERENCE_DEADLINE_SECONDS", "SYNTHETIC_SECRET")]
    [InlineData("INFERENCE_DEADLINE_SECONDS", "1")]
    public void InvalidLimitsFailWithoutValues(string key, string value)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        var error = Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(config, Path.GetTempPath()));
        Assert.Contains(key, error.Message);
        Assert.DoesNotContain("SYNTHETIC_SECRET", error.ToString());
    }
}
