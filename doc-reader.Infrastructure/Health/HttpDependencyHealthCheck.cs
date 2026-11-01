using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace doc_reader.Infrastructure.Health;

public sealed class HttpDependencyHealthCheck(IHttpClientFactory clients, Uri endpoint, string clientName = "health-probes") : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = clients.CreateClient(clientName);
            using var response = await client.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy();
        }
        catch (HttpRequestException)
        {
            // Do not surface URLs, response bodies or upstream exception messages.
            return HealthCheckResult.Unhealthy();
        }
    }
}
