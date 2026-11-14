using System.Net;
using System.Text.Json;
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
    [InlineData(true, 200, HealthStatus.Healthy)]
    [InlineData(true, 404, HealthStatus.Unhealthy)]
    [InlineData(false, 200, HealthStatus.Healthy)]
    [InlineData(false, 404, HealthStatus.Unhealthy)]
    public async Task ConfiguredModelProbeRequiresTheSpecificModel(bool ollama, int status, HealthStatus expected)
    {
        var handler = new StubHandler(async (request, token) =>
        {
            Assert.Equal(ollama ? HttpMethod.Post : HttpMethod.Get, request.Method);
            if (ollama) Assert.Contains("configured-model", await request.Content!.ReadAsStringAsync(token));
            return new HttpResponseMessage((HttpStatusCode)status);
        });
        var check = new InferenceModelHealthCheck(new ClientFactory(handler), new Uri("http://localhost/model"), "configured-model", ollama);
        var result = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(expected, result.Status);
        Assert.Null(result.Exception);
        Assert.Null(result.Description);
    }

    [Theory]
    [InlineData(200, HealthStatus.Healthy)]
    [InlineData(404, HealthStatus.Unhealthy)]
    public async Task RegisteredOllamaProbeChecksConfiguredModelInsteadOfRuntimeOnly(int status, HealthStatus expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["OLLAMA_MODEL"] = "test-model:latest" }).Build();
        var options = BackendOptions.Read(configuration, Path.GetTempPath());
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddServiceHealth(HealthProbeOptions.FromConfiguration(configuration, options.Endpoints), options);
        var calls = 0;
        services.AddHttpClient("inference-health-probes").ConfigurePrimaryHttpMessageHandler(() => new StubHandler(async (request, token) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/show", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal("test-model:latest", body.RootElement.GetProperty("model").GetString());
            return new HttpResponseMessage((HttpStatusCode)status);
        }));
        using var provider = services.BuildServiceProvider();
        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(entry => entry.Name == "ollama");
        Assert.Equal(expected, report.Status);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(200, HealthStatus.Healthy)]
    [InlineData(404, HealthStatus.Unhealthy)]
    public async Task RegisteredOpenAiProbeChecksConfiguredModelIdentifier(int status, HealthStatus expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["INFERENCE_PROVIDER"] = "openai",
            ["INFERENCE_BASE_URL"] = "http://127.0.0.1:8000/v1/",
            ["INFERENCE_MODEL"] = "test-model",
            ["INFERENCE_CONTEXT_LENGTH"] = "4096",
            ["INFERENCE_REQUEST_TIMEOUT_SECONDS"] = "10"
        }).Build();
        var options = BackendOptions.Read(configuration, Path.GetTempPath());
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddServiceHealth(HealthProbeOptions.FromConfiguration(configuration, options.Endpoints), options);
        services.AddHttpClient("inference-health-probes").ConfigurePrimaryHttpMessageHandler(() => new StubHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/v1/models/test-model", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status));
        }));
        using var provider = services.BuildServiceProvider();
        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(entry => entry.Name == "inference");
        Assert.Equal(expected, report.Status);
    }

    [Fact]
    public void WorkerHeartbeatRequiresProgressAndClearsOnStop()
    {
        var state = new QueueWorkerState();
        Assert.False(state.IsResponsive(TimeSpan.FromMinutes(1)));
        state.Started();
        Assert.False(state.IsResponsive(TimeSpan.FromMinutes(1)));
        state.PollSucceeded();
        Assert.True(state.IsResponsive(TimeSpan.FromMinutes(1)));
        Assert.False(state.IsResponsive(TimeSpan.FromTicks(-1)));
        state.PollFailed(); state.Progress();
        Assert.False(state.IsResponsive(TimeSpan.FromMinutes(1)));
        state.PollSucceeded();
        state.Stopped();
        Assert.False(state.IsResponsive(TimeSpan.FromMinutes(1)));
    }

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
