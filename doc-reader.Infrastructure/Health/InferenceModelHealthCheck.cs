using System.Net.Http.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace doc_reader.Infrastructure.Health;

// Ollama /api/show and OpenAI-compatible GET /models/{id} check the configured model,
// without returning provider responses, model names or credentials to clients.
public sealed class InferenceModelHealthCheck(IHttpClientFactory clients, Uri endpoint, string model, bool ollama) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = clients.CreateClient("inference-health-probes");
            using var request = new HttpRequestMessage(ollama ? HttpMethod.Post : HttpMethod.Get, endpoint);
            if (ollama) request.Content = JsonContent.Create(new { model });
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return HealthCheckResult.Unhealthy(); }
        catch (HttpRequestException) { return HealthCheckResult.Unhealthy(); }
    }
}
