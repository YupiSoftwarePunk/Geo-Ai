using System.Net;
using System.Text.Json;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Health;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Xunit;
using OllamaSharp;

namespace doc_reader.Tests;

public sealed class InferenceSecurityTests
{
    private const string Secret = "SYNTHETIC_INFERENCE_SECRET";
    private static IConfiguration Config(params (string Key, string? Value)[] entries) => new ConfigurationBuilder()
        .AddInMemoryCollection(entries.ToDictionary(e => e.Key, e => e.Value)).Build();

    [Theory]
    [InlineData("http://example.com/", false)]
    [InlineData("http://192.168.1.2/", false)]
    [InlineData("http://169.254.169.254/", false)]
    [InlineData("http://0.0.0.0/", false)]
    [InlineData("http://[::]/", false)]
    [InlineData("http://localhost.example.com/", false)]
    [InlineData("http://localhost/", true)]
    [InlineData("http://127.0.0.1/prefix/", true)]
    [InlineData("http://[::1]/", true)]
    [InlineData("http://[::ffff:127.0.0.1]/", true)]
    [InlineData("http://user:SYNTHETIC_INFERENCE_SECRET@localhost/", false)]
    public void BothProvidersRejectNonlocalEndpointsWithoutLeakingValues(string url, bool allowed)
    {
        foreach (var provider in new[] { "ollama", "openai" })
        {
            var key = provider == "ollama" ? "OLLAMA_URL" : "INFERENCE_BASE_URL";
            var config = Config(("INFERENCE_PROVIDER", provider), (key, url), ("INFERENCE_MODEL", "local"),
                ("INFERENCE_CONTEXT_LENGTH", "4096"), ("INFERENCE_REQUEST_TIMEOUT_SECONDS", "10"));
            if (allowed) Assert.NotNull(BackendOptions.Read(config, Path.GetTempPath()));
            else
            {
                var error = Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(config, Path.GetTempPath()));
                Assert.Contains(key, error.Message);
                Assert.DoesNotContain(url, error.ToString());
                Assert.DoesNotContain(Secret, error.ToString());
                Assert.Null(error.InnerException);
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("secret\r\nInjected: value")]
    [InlineData(" secret ")]
    public void MalformedCredentialIsRejectedSafely(string value)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => InferenceOptions.Read(Config(("INFERENCE_API_KEY", value))));
        Assert.Contains("INFERENCE_API_KEY", error.Message);
        Assert.DoesNotContain("Injected", error.ToString());
    }

    [Fact]
    public async Task CredentialIsRedactedAndNeverSentToAnotherDestination()
    {
        var options = InferenceOptions.Read(Config(("INFERENCE_API_KEY", Secret)));
        Assert.DoesNotContain(Secret, options.ToString());
        Assert.DoesNotContain(Secret, JsonSerializer.Serialize(options));
        var calls = 0;
        using var handler = new InferenceHttpHandler([new("http://localhost:11434/")], options.Credential,
            new Stub(request =>
            {
                calls++;
                Assert.Equal("Bearer " + Secret, request.Headers.Authorization!.ToString());
                return new(HttpStatusCode.OK);
            }));
        using var client = new HttpClient(handler);
        using var good = await client.GetAsync("http://localhost:11434/api/tags");
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://localhost:11435/api/tags"));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://example.com/api/tags"));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RealLoopbackConnectionNeverFollowsRedirectOrExposesFailureBody()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        var redirected = 0;
        app.MapGet("/redirect", (HttpContext context) =>
        {
            Assert.Equal("Bearer " + Secret, context.Request.Headers.Authorization.ToString());
            context.Response.StatusCode = 302;
            context.Response.Headers.Location = "/target";
        });
        app.MapGet("/target", () => { redirected++; return "unexpected"; });
        app.MapGet("/failure", () => Results.Text(Secret, statusCode: 500));
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var endpoint = new UriBuilder(address) { Host = "localhost" }.Uri;
        using var handler = new InferenceHttpHandler([endpoint], InferenceOptions.Read(Config(("INFERENCE_API_KEY", Secret))).Credential);
        using var client = new HttpClient(handler) { BaseAddress = endpoint };
        foreach (var path in new[] { "redirect", "failure" })
        {
            var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(path));
            Assert.DoesNotContain(Secret, error.ToString());
            Assert.Null(error.InnerException);
            Assert.Equal(path == "redirect" ? HttpStatusCode.Found : HttpStatusCode.InternalServerError, error.StatusCode);
        }
        Assert.Equal(0, redirected);
        using var transport = InferenceHttpHandler.CreateTransport();
        Assert.False(transport.AllowAutoRedirect);
        Assert.False(transport.UseCookies);
        Assert.False(transport.UseProxy);
    }

    [Theory]
    [InlineData("ollama")]
    [InlineData("openai")]
    public async Task HealthCredentialIsOnlyUsedForInferenceAndNotLogged(string modelProvider)
    {
        var configuration = Config(("INFERENCE_API_KEY", Secret), ("INFERENCE_PROVIDER", modelProvider),
            ("INFERENCE_BASE_URL", "http://127.0.0.1:8000/v1/"), ("INFERENCE_MODEL", "local"),
            ("INFERENCE_CONTEXT_LENGTH", "4096"), ("INFERENCE_REQUEST_TIMEOUT_SECONDS", "10"));
        var options = BackendOptions.Read(configuration, Path.GetTempPath());
        var logs = new LogCapture();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddProvider(logs));
        services.AddServiceHealth(HealthProbeOptions.FromConfiguration(configuration), options);
        var calls = 0;
        services.AddHttpClient("inference-health-probes").ConfigurePrimaryHttpMessageHandler(() =>
            new InferenceHttpHandler([HealthProbeOptions.FromConfiguration(configuration).OllamaEndpoint], options.Inference.Credential, new Stub(request =>
            {
                calls++;
                Assert.Equal("Bearer " + Secret, request.Headers.Authorization!.ToString());
                return new(HttpStatusCode.OK);
            })));
        services.AddHttpClient("health-probes").ConfigurePrimaryHttpMessageHandler(() => new Stub(request =>
        {
            calls++;
            Assert.Null(request.Headers.Authorization);
            return new(HttpStatusCode.OK);
        }));
        using var provider = services.BuildServiceProvider();
        var result = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(r => r.Name is "ollama" or "inference" or "qdrant");
        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal(2, calls);
        Assert.DoesNotContain(Secret, string.Join("\n", logs.Messages));
        Assert.DoesNotContain(Secret, JsonSerializer.Serialize(result));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeProtocolErrorsDoNotExposeProviderText(bool streaming)
    {
        using var http = new HttpClient(new Stub(_ => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { error = Secret }) + "\n")
        }))
        { BaseAddress = new("http://localhost:11434/") };
        var runtime = BackendOptions.Read(Config(), Path.GetTempPath()).Model;
        var client = new OllamaTextGenerationClient(new OllamaApiClient(http), runtime);
        var error = await Assert.ThrowsAnyAsync<Exception>(() => client.ChatAsync([new("user", "Привет")], new("local", 4096), default,
            streaming ? (_, _) => Task.CompletedTask : null));
        Assert.DoesNotContain(Secret, error.ToString());
        Assert.Null(error.InnerException);
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(send(request));
    }
    private sealed class LogCapture : ILoggerProvider, ILogger
    {
        internal List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        { lock (Messages) Messages.Add(formatter(state, exception) + exception); }
    }
}
