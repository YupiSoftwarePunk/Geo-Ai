using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Health;

public sealed class QueueHealthCheck(ChatDbContext database, QueueWorkerState? worker = null, BackendOptions? options = null, HealthProbeOptions? probes = null) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await database.ProcessingJobs.AsNoTracking().AnyAsync(cancellationToken);
        if (worker is null || options is null || probes is null) return HealthCheckResult.Unhealthy();
        var maximumAge = options.QueueWorkerHeartbeatTimeout ?? options.DocumentWorkerPollInterval + probes.Timeout;
        return worker.IsResponsive(maximumAge) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
    }
}
