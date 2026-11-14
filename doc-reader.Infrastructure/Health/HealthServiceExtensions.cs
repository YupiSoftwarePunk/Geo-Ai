using Microsoft.Extensions.Diagnostics.HealthChecks;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.AI;

namespace doc_reader.Infrastructure.Health;

public static class HealthServiceExtensions
{
    public static IServiceCollection AddServiceHealth(this IServiceCollection services, HealthProbeOptions probes, BackendOptions? options = null)
    {
        services.AddSingleton(probes);
        services.AddHttpClient("health-probes", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false });
        services.AddHttpClient("inference-health-probes", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new InferenceHttpHandler(
                new[] { probes.OllamaEndpoint }.Concat(options?.Inference.Provider == InferenceProvider.Ollama ? options.OllamaWorkerEndpoints : []), options?.Inference.Credential));
        services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
            .AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"], timeout: probes.Timeout)
            .AddCheck<QueueHealthCheck>("queue", tags: ["ready"], timeout: probes.Timeout)
            .Add(new HealthCheckRegistration(probes.InferenceName, provider =>
                new HttpDependencyHealthCheck(provider.GetRequiredService<IHttpClientFactory>(), probes.OllamaEndpoint, "inference-health-probes"),
                HealthStatus.Unhealthy, ["ready"], probes.Timeout))
            .Add(new HealthCheckRegistration("qdrant", provider =>
                new HttpDependencyHealthCheck(provider.GetRequiredService<IHttpClientFactory>(), probes.QdrantEndpoint),
                HealthStatus.Unhealthy, ["ready"], probes.Timeout));
        foreach (var endpoint in options?.Inference.Provider == InferenceProvider.Ollama ? options.OllamaWorkerEndpoints.Skip(1) : [])
        {
            var health = new Uri(endpoint, "api/tags");
            services.AddHealthChecks().Add(new HealthCheckRegistration("ollama-worker-" + endpoint.Port, provider =>
                new HttpDependencyHealthCheck(provider.GetRequiredService<IHttpClientFactory>(), health, "inference-health-probes"),
                HealthStatus.Unhealthy, ["ready"], probes.Timeout));
        }
        return services;
    }
}
