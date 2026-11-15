using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace doc_reader.Tests;

public sealed class DocumentWorkerHousekeepingTests
{
    [Fact]
    public async Task MissingIndexingQuotaDoesNotClaimJob()
    {
        var jobs = new PollingJobs();
        var service = new DocumentProcessingService(new EmptyDocumentCatalogStore(), new SlowRecovery(), jobs, new UnusedReader(), new UnusedIndex(), executor: new MissingQuotaExecutor());
        await Assert.ThrowsAsync<FeatureNotConfiguredException>(() => service.ProcessNextAsync(default));
        Assert.Equal(0, Volatile.Read(ref jobs.Calls));
    }

    [Fact]
    public async Task WorkerStillRunsRecoveryWhenIndexingQuotaIsMissing()
    {
        var processing = new SlowRecovery();
        var jobs = new PollingJobs();
        var services = new ServiceCollection();
        services.AddSingleton<IDocumentProcessingStore>(processing);
        services.AddSingleton<IProcessingJobStore>(jobs);
        services.AddSingleton<IDocumentCatalogStore, EmptyDocumentCatalogStore>();
        services.AddSingleton<IDocumentContentReader, UnusedReader>();
        services.AddSingleton<IDocumentIndex, UnusedIndex>();
        services.AddSingleton<IRuntimeSettings, EmptySystemAdministration>();
        services.AddSingleton<IInferenceExecutor, MissingQuotaExecutor>();
        services.AddScoped<DocumentProcessingService>();
        await using var provider = services.BuildServiceProvider();
        var options = DocumentExtractionIntegrationTests.Options(Path.GetTempPath()) with { DocumentWorkerPollInterval = TimeSpan.FromMilliseconds(25) };
        using var worker = new DocumentProcessingWorker(provider.GetRequiredService<IServiceScopeFactory>(), options, NullLogger<DocumentProcessingWorker>.Instance);
        await worker.StartAsync(default);
        try
        {
            await processing.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, Volatile.Read(ref jobs.Calls));
        }
        finally { await worker.StopAsync(default); }
        Assert.True(processing.Canceled);
    }

    [Fact]
    public async Task SlowRecoveryDoesNotBlockQueueOrStartConcurrentRecovery()
    {
        var processing = new SlowRecovery();
        var jobs = new PollingJobs();
        var services = new ServiceCollection();
        services.AddSingleton<IDocumentProcessingStore>(processing);
        services.AddSingleton<IProcessingJobStore>(jobs);
        services.AddSingleton<IDocumentCatalogStore, EmptyDocumentCatalogStore>();
        services.AddSingleton<IDocumentContentReader, UnusedReader>();
        services.AddSingleton<IDocumentIndex, UnusedIndex>();
        services.AddSingleton<IRuntimeSettings, EmptySystemAdministration>();
        services.AddSingleton<IInferenceExecutor, ImmediateInferenceExecutor>();
        services.AddScoped<DocumentProcessingService>();
        await using var provider = services.BuildServiceProvider();
        var options = DocumentExtractionIntegrationTests.Options(Path.GetTempPath()) with { DocumentWorkerPollInterval = TimeSpan.FromMilliseconds(25) };
        using var worker = new DocumentProcessingWorker(provider.GetRequiredService<IServiceScopeFactory>(), options, NullLogger<DocumentProcessingWorker>.Instance);
        await worker.StartAsync(default);
        try
        {
            await processing.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await jobs.Polled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, Volatile.Read(ref processing.Calls));
            Assert.True(Volatile.Read(ref jobs.Calls) > 1);
        }
        finally { await worker.StopAsync(default); }
        Assert.True(processing.Canceled);
    }

    private sealed class SlowRecovery : IDocumentProcessingStore
    {
        internal int Calls;
        internal bool Canceled;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task RecoverExpiredAsync(DateTime cutoff, CancellationToken token)
        {
            Interlocked.Increment(ref Calls); Entered.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { Canceled = true; throw; }
        }
        public Task<ProcessingJob> EnqueueRefreshAsync(Guid a, Guid d, Guid? s, string r, CancellationToken t) => throw new NotSupportedException();
        public Task<SourceDocument> PublishRefreshAsync(ProcessingJobClaim c, DocumentContentSnapshot s, CancellationToken t) => throw new NotSupportedException();
        public Task ValidateRemovalAsync(Guid a, SourceDocument d, CancellationToken t) => throw new NotSupportedException();
        public Task RemoveIndexExclusiveAsync(Guid a, Guid d, string r, Func<SourceDocument, CancellationToken, Task> remove, CancellationToken t) => throw new NotSupportedException();
        public Task<bool> RecoverIndexRemovalAsync(Func<SourceDocument, CancellationToken, Task> remove, CancellationToken t) => Task.FromResult(false);
        public Task DeleteSourceAsync(Guid a, Guid d, string r, Func<SourceDocument, CancellationToken, Task> remove, CancellationToken t) => throw new NotSupportedException();
        public Task<bool> RecoverSourceDeletionAsync(Func<SourceDocument, CancellationToken, Task> remove, CancellationToken t) => Task.FromResult(false);
        public Task<SourceDocument> ReadWorkAsync(ProcessingJobClaim c, CancellationToken t) => throw new NotSupportedException();
        public Task ValidateWorkAsync(ProcessingJobClaim c, CancellationToken t) => throw new NotSupportedException();
        public Task ValidateSourceAsync(ProcessingJobClaim c, string h, CancellationToken t) => throw new NotSupportedException();
        public Task SetStageAsync(ProcessingJobClaim c, ProcessingJobStage s, CancellationToken t) => throw new NotSupportedException();
    }

    private sealed class PollingJobs : IProcessingJobStore
    {
        internal int Calls;
        internal readonly TaskCompletionSource Polled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ProcessingJobClaim?> ClaimNextAsync(CancellationToken token)
        { if (Interlocked.Increment(ref Calls) >= 2) Polled.TrySetResult(); return Task.FromResult<ProcessingJobClaim?>(null); }
        public Task<IReadOnlyList<ProcessingJob>> ListManagedAsync(Guid a, int o, int l, CancellationToken t) => throw new NotSupportedException();
        public Task<ProcessingJob?> FindManagedAsync(Guid a, Guid j, CancellationToken t) => throw new NotSupportedException();
        public Task<ProcessingJob> EnqueueAsync(Guid a, Guid d, Guid? s, Guid? p, string r, CancellationToken t) => throw new NotSupportedException();
        public Task<ProcessingJob> EnqueueRefreshAsync(Guid a, Guid d, Guid? s, string r, CancellationToken t) => throw new NotSupportedException();
        public Task<ProcessingJob> CompleteAsync(ProcessingJobClaim c, ProcessingFailure? f, IReadOnlyList<ProcessingWarning> w, int? n, string? h, string? k, CancellationToken t) => throw new NotSupportedException();
    }

    private sealed class UnusedReader : IDocumentContentReader
    { public Task<DocumentContentSnapshot> ReadAsync(string path, CancellationToken token) => throw new NotSupportedException(); }
    private sealed class UnusedIndex : IDocumentIndex
    {
        public Task<int> IndexAsync(SourceDocument document, Func<CancellationToken, Task> validate, CancellationToken token) => throw new NotSupportedException();
        public Task RemoveAsync(Guid id, Func<CancellationToken, Task> validate, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class MissingQuotaExecutor : IInferenceExecutor
    {
        public void ValidateIndexingConfiguration() => throw new FeatureNotConfiguredException();
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken token) => throw new NotSupportedException();
        public Task<T> ExecuteIndexingAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken token) => throw new NotSupportedException();
        public Task<T> ExecuteAfterAsync<T>(Guid id, Func<CancellationToken, ValueTask<IDisposable>> acquire, Func<CancellationToken, Task<T>> action, CancellationToken token) => throw new NotSupportedException();
    }
}
