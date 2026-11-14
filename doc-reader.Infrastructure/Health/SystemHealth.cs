using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
namespace doc_reader.Infrastructure.Health;

public sealed class SystemHealth(HealthCheckService health) : ISystemHealth
{
    public async Task<SystemStatusResponse> ReadAsync(CancellationToken token)
    {
        var report = await health.CheckHealthAsync(entry => entry.Tags.Contains("ready") || entry.Tags.Contains("live"), token);
        string State(string name) => report.Entries.TryGetValue(name, out var entry) ? entry.Status.ToString().ToLowerInvariant() : "unknown";
        var model = report.Entries.Where(item => item.Key is not ("self" or "postgres" or "qdrant" or "queue")).Select(item => item.Value.Status).ToArray();
        return new(State("self"), model.Length == 0 ? "unknown" : model.Min().ToString().ToLowerInvariant(), State("postgres"), State("qdrant"), null, null) { Queue = State("queue") };
    }
}
