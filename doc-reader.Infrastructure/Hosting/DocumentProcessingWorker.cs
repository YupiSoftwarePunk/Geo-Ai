using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Hosting;
namespace doc_reader.Infrastructure.Hosting;

public sealed class DocumentProcessingWorker(IServiceScopeFactory scopes, BackendOptions options, ILogger<DocumentProcessingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IDocumentProcessingStore>()
                    .RecoverExpiredAsync(DateTime.UtcNow - options.InferenceRequests.RequestTimeout, stoppingToken);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                deadline.CancelAfter(options.InferenceRequests.RequestTimeout);
                if (await scope.ServiceProvider.GetRequiredService<DocumentProcessingService>().ProcessNextAsync(deadline.Token)) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError("Document worker failed with {ExceptionType}.", error.GetType().Name); }
            try { await Task.Delay(options.DocumentWorkerPollInterval, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
