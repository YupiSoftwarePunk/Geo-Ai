using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Hosting;
using doc_reader.Infrastructure.Health;
using System.Diagnostics;
namespace doc_reader.Infrastructure.Hosting;

public sealed class DocumentProcessingWorker(IServiceScopeFactory scopes, BackendOptions options, ILogger<DocumentProcessingWorker> logger, QueueWorkerState? state = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var active = new List<Task<bool>>();
        Task? maintenance = null;
        long lastMaintenance = 0;
        state?.Started();
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    active.RemoveAll(task => task.IsCompleted);
                    await using var scope = scopes.CreateAsyncScope();
                    var settings = await scope.ServiceProvider.GetRequiredService<IRuntimeSettings>().ReadAsync(token);
                    state?.Progress();
                    // Recovery and retention are instance-level housekeeping, not part
                    // of each job. A slow external dependency must not multiply recovery
                    // requests or block the queue from being polled.
                    if ((maintenance is null || maintenance.IsCompleted) &&
                        (lastMaintenance == 0 || Stopwatch.GetElapsedTime(lastMaintenance) >= options.DocumentWorkerPollInterval))
                    {
                        lastMaintenance = Stopwatch.GetTimestamp();
                        maintenance = RunMaintenance(token);
                    }
                    var capacity = Math.Min(settings.MaxConcurrentJobs ?? 1, (long)options.InferenceRequests.MaxConcurrentRequests + options.InferenceRequests.QueueCapacity);
                    while (active.Count < capacity) active.Add(RunOne(token));
                    if (active.Count > 0)
                    {
                        var next = await Task.WhenAny(active.Cast<Task>().Append(Task.Delay(options.DocumentWorkerPollInterval, token)));
                        if (next is not Task<bool> completed || await completed) continue;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception error) { state?.PollFailed(); logger.LogError("Document worker failed with {ExceptionType}.", error.GetType().Name); }
                await Task.Delay(options.DocumentWorkerPollInterval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { state?.Stopped(); await Task.WhenAll(active); if (maintenance is not null) await maintenance; }
    }
    private async Task<bool> RunOne(CancellationToken token)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<DocumentProcessingService>().ProcessNextAsync(token, state is null ? null : state.PollSucceeded);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception error) { state?.PollFailed(); logger.LogError("Document worker failed with {ExceptionType}.", error.GetType().Name); return false; }
    }

    private async Task RunMaintenance(CancellationToken token)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IDocumentProcessingStore>().RecoverExpiredAsync(DateTime.UtcNow - options.InferenceRequests.RequestTimeout, token);
            try { await scope.ServiceProvider.GetRequiredService<DocumentProcessingService>().RecoverIndexRemovalAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) { logger.LogError("Index removal recovery failed with {ExceptionType}.", error.GetType().Name); }
            try { await scope.ServiceProvider.GetRequiredService<DocumentProcessingService>().RecoverSourceDeletionAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) { logger.LogError("Source deletion recovery failed with {ExceptionType}.", error.GetType().Name); }
            try { await scope.ServiceProvider.GetRequiredService<IDocumentCatalogStore>().PruneOneVersionArchiveAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) { logger.LogError("Document version retention failed with {ExceptionType}.", error.GetType().Name); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { state?.PollFailed(); logger.LogError("Document worker recovery failed with {ExceptionType}.", error.GetType().Name); }
    }
}
