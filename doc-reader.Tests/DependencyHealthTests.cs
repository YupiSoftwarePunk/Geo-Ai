using System.Net;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Health;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace doc_reader.Tests;

public sealed class DependencyHealthTests
{
    [Theory]
    [InlineData(200, HealthStatus.Healthy)]
    [InlineData(302, HealthStatus.Unhealthy)]
    [InlineData(500, HealthStatus.Unhealthy)]
    public async Task HttpProbeChecksStatusWithoutReadingBody(int code, HealthStatus expected)
    {
        var handler = new StubHandler((request, _) =>
        {
            Assert.Equal("/api/tags", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)code));
        });
        var check = new HttpDependencyHealthCheck(new ClientFactory(handler), new Uri("http://localhost/api/tags"));
        var result = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(expected, result.Status);
        Assert.Null(result.Exception);
    }

    [Fact]
    public async Task NetworkErrorsDoNotEscapeAsExceptionDetails()
    {
        var check = new HttpDependencyHealthCheck(new ClientFactory(new StubHandler((_, _) => throw new HttpRequestException("SYNTHETIC_SECRET"))),
            new Uri("http://localhost/api/tags"));
        var result = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Null(result.Exception);
        Assert.Null(result.Description);
    }

    [Fact]
    public async Task RegisteredChecksRespectTimeoutAndLiveDoesNotCallDependencies()
    {
        var calls = 0;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddServiceHealth(new HealthProbeOptions(new Uri("http://localhost/api/tags"), new Uri("http://localhost/healthz"), TimeSpan.FromMilliseconds(100)));
        services.AddHttpClient("health-probes").ConfigurePrimaryHttpMessageHandler(() => new StubHandler(async (_, token) =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        services.AddHttpClient("inference-health-probes").ConfigurePrimaryHttpMessageHandler(() => new StubHandler(async (_, token) =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        using var provider = services.BuildServiceProvider();
        var health = provider.GetRequiredService<HealthCheckService>();
        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync(r => r.Tags.Contains("live"))).Status);
        Assert.Equal(0, calls);
        var report = await health.CheckHealthAsync(r => r.Name is "ollama" or "qdrant").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        Assert.Equal(2, calls);
        Assert.Equal(2, report.Entries.Count);
        Assert.All(provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.Where(r => r.Tags.Contains("ready")),
            registration => Assert.Equal(TimeSpan.FromMilliseconds(100), registration.Timeout));
    }

    [Theory]
    [InlineData("HEALTH_CHECK_TIMEOUT_SECONDS", "0")]
    [InlineData("HEALTH_CHECK_TIMEOUT_SECONDS", "SYNTHETIC_SECRET")]
    [InlineData("OLLAMA_URL", "http://user:SYNTHETIC_SECRET@localhost")]
    [InlineData("OLLAMA_URL", "file:///SYNTHETIC_SECRET")]
    [InlineData("QDRANT_HTTP_PORT", "SYNTHETIC_SECRET")]
    [InlineData("QDRANT_HOST", "http://SYNTHETIC_SECRET")]
    public void InvalidProbeSettingsAreSanitized(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        var error = Assert.Throws<ApplicationConfigurationException>(() => HealthProbeOptions.FromConfiguration(configuration));
        Assert.Contains(key, error.Message);
        Assert.DoesNotContain("SYNTHETIC_SECRET", error.ToString());
    }

    [Fact]
    public async Task AdditionalInferenceWorkerFailureMakesReadinessUnhealthy()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["START_LOCAL_SERVICES"] = "true"
        }).Build();
        var options = BackendOptions.Read(configuration, Path.GetTempPath());
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddServiceHealth(HealthProbeOptions.FromConfiguration(configuration, options.Endpoints), options);
        services.AddHttpClient("inference-health-probes").ConfigurePrimaryHttpMessageHandler(() => new StubHandler((request, _) =>
            Task.FromResult(new HttpResponseMessage(request.RequestUri!.Port == 11435 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK))));
        using var provider = services.BuildServiceProvider();
        var health = provider.GetRequiredService<HealthCheckService>();
        var report = await health.CheckHealthAsync(registration => registration.Name.StartsWith("ollama"));
        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        Assert.Equal(2, report.Entries.Count);
        Assert.Equal(HealthStatus.Healthy, report.Entries["ollama"].Status);
        Assert.Equal(HealthStatus.Unhealthy, report.Entries["ollama-worker-11435"].Status);
    }

    private sealed class ClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
