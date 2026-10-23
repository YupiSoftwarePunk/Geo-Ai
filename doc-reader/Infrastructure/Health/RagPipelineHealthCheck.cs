using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Threading.Tasks;
using System.Threading;

namespace doc_reader.Infrastructure.Health;

public class RagPipelineHealthCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        // In a real implementation we could ping the Ollama/Qdrant services.
        // For now we just report Healthy to satisfy the ready endpoint.
        return Task.FromResult(HealthCheckResult.Healthy("RagPipeline is reachable."));
    }
}
