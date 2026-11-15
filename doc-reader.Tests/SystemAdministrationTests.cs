using System.Net;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Health;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;
namespace doc_reader.Tests;

public sealed class SystemAdministrationTests
{
    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("knowledge_admin")]
    [InlineData("auditor")]
    public async Task AllThreeOperationsRequireSystemAdmin(string role)
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync(role);
        foreach (var path in new[] { "/api/admin/settings", "/api/admin/status" })
        {
            using var response = await host.SendAsync(HttpMethod.Get, path);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("11435", body);
            Assert.DoesNotContain("SYNTHETIC_SECRET", body);
        }
        using var write = await host.SendAsync(HttpMethod.Put, "/api/admin/settings", """{"maxFileSizeBytes":null,"modelTimeoutSeconds":null,"maxConcurrentJobs":null}""");
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"maxFileSizeBytes\":0,\"modelTimeoutSeconds\":null,\"maxConcurrentJobs\":null}")]
    [InlineData("{\"maxFileSizeBytes\":null,\"modelTimeoutSeconds\":2147484,\"maxConcurrentJobs\":null}")]
    [InlineData("{\"maxFileSizeBytes\":null,\"modelTimeoutSeconds\":null,\"maxConcurrentJobs\":null,\"apiKey\":\"PRIVATE_SECRET\"}")]
    public async Task SettingsRejectMissingInvalidAndUnknownFields(string body)
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync("admin");
        using var result = await host.SendAsync(HttpMethod.Put, "/api/admin/settings", body);
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode); Assert.DoesNotContain("PRIVATE_SECRET", await result.Content.ReadAsStringAsync());
    }
    [Fact]
    public async Task FileLimitIsHotAndBoundsExtractionAndDownload()
    {
        var root = Path.Combine(Path.GetTempPath(), "settings-files-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            var options = BackendOptions.Read(new ConfigurationBuilder().Build(), root) with { Storage = new(root, root) };
            var settings = new Mutable { Value = new(4, null, null) }; await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "12345");
            var reader = new DocumentContentReader(options, settings); var download = new DocumentFileReader(options, settings);
            await Assert.ThrowsAsync<DocumentTooLargeException>(() => reader.ReadAsync("file.txt", default));
            await Assert.ThrowsAsync<DocumentTooLargeException>(() => download.ReadAsync("file.txt", default));
            settings.Value = new(null, null, null);
            await Assert.ThrowsAsync<FeatureNotConfiguredException>(() => reader.ReadAsync("file.txt", default));
            await Assert.ThrowsAsync<FeatureNotConfiguredException>(() => download.ReadAsync("file.txt", default));
            settings.Value = new(5, null, null);
            Assert.Equal("12345", (await reader.ReadAsync("file.txt", default)).Text); Assert.Equal(5, (await download.ReadAsync("file.txt", default))!.Content.Length);
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task DeadlineChangeAppliesOnlyToNewOperations()
    {
        var clock = new ManualInferenceClock(); var settings = new Mutable { Value = new(null, 10, null) };
        using var executor = new InferenceExecutor(InferenceRequestLimits.Default with { MaxConcurrentRequests = 2 }, clock, settings);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = executor.ExecuteAsync(async token => { await release.Task.WaitAsync(token); return 1; }, default);
        settings.Value = new(null, 1, null);
        var current = executor.ExecuteAsync(async token => { await Task.Delay(Timeout.InfiniteTimeSpan, token); return 2; }, default);
        clock.Advance(TimeSpan.FromSeconds(2)); await Assert.ThrowsAsync<InferenceTimeoutException>(() => current);
        Assert.False(old.IsCompleted); release.SetResult(); Assert.Equal(1, await old);
    }
    [Fact]
    public async Task HealthMapsWorstWorkerAndNeverReturnsInternalDiagnostics()
    {
        var result = await new SystemHealth(new Checks()).ReadAsync(default);
        Assert.Equal("unhealthy", result.Model); Assert.Equal("unknown", result.Qdrant); Assert.Equal("healthy", result.Queue);
        Assert.DoesNotContain("PRIVATE", System.Text.Json.JsonSerializer.Serialize(result));
    }
    private sealed class Checks : HealthCheckService
    {
        public override Task<HealthReport> CheckHealthAsync(Func<HealthCheckRegistration, bool>? predicate, CancellationToken cancellationToken = default) =>
            Task.FromResult(new HealthReport(new Dictionary<string, HealthReportEntry>
            { ["self"] = new(HealthStatus.Healthy, "PRIVATE_URL", TimeSpan.Zero, null, null), ["ollama"] = new(HealthStatus.Healthy, null, TimeSpan.Zero, null, null), ["ollama-worker-2"] = new(HealthStatus.Unhealthy, "PRIVATE_SECRET", TimeSpan.Zero, new Exception("PRIVATE"), null), ["queue"] = new(HealthStatus.Healthy, null, TimeSpan.Zero, null, null) }, TimeSpan.Zero));
    }

    [Fact]
    public async Task UnhealthyQueueDoesNotMisreportAnUnhealthyModel()
    {
        var result = await new SystemHealth(new QueueUnhealthy()).ReadAsync(default);
        Assert.Equal("healthy", result.Model);
        Assert.Equal("unhealthy", result.Queue);
    }
    private sealed class QueueUnhealthy : HealthCheckService
    {
        public override Task<HealthReport> CheckHealthAsync(Func<HealthCheckRegistration, bool>? predicate, CancellationToken cancellationToken = default) =>
            Task.FromResult(new HealthReport(new Dictionary<string, HealthReportEntry>
            { ["ollama"] = new(HealthStatus.Healthy, null, TimeSpan.Zero, null, null), ["queue"] = new(HealthStatus.Unhealthy, null, TimeSpan.Zero, null, null) }, TimeSpan.Zero));
    }

    [Fact]
    public async Task StatusDeadlineBoundsQueueQueryEvenWhenItIgnoresCancellation()
    {
        var service = new SystemAdministrationService(new StalledCounts(), new ImmediateHealth(), new SystemStatusOptions(TimeSpan.FromMilliseconds(50)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.StatusAsync(Guid.NewGuid(), default).WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task AdministrativeStatusReturns503WhenQueueDiagnosticsStall()
    {
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddSingleton<ISystemAdministrationStore>(new StalledCounts());
            services.AddSingleton<ISystemHealth>(new ImmediateHealth());
            services.AddSingleton(new SystemStatusOptions(TimeSpan.FromMilliseconds(50)));
        });
        await host.LoginAsync("admin");
        using var response = await host.SendAsync(HttpMethod.Get, "/api/admin/status").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("11435", body);
        Assert.DoesNotContain("SYNTHETIC_SECRET", body);
    }

    private sealed class StalledCounts : ISystemAdministrationStore
    {
        public Task RequireAdminAsync(Guid actorId, CancellationToken token) => Task.CompletedTask;
        public Task<(int Queued, int Processing)> CountsAsync(Guid actorId, CancellationToken token) => new TaskCompletionSource<(int, int)>().Task;
        public Task<SystemSettingsResponse> GetAsync(Guid actorId, CancellationToken token) => throw new NotSupportedException();
        public Task<SystemSettingsResponse> SaveAsync(Guid actorId, SaveSystemSettingsRequest request, string requestId, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class ImmediateHealth : ISystemHealth
    {
        public Task<SystemStatusResponse> ReadAsync(CancellationToken token) => Task.FromResult(new SystemStatusResponse("healthy", "healthy", "healthy", "healthy", null, null));
    }
    internal sealed class Mutable : IRuntimeSettings
    { internal SystemSettingsResponse Value = new(null, null, null); public Task<SystemSettingsResponse> ReadAsync(CancellationToken token) => Task.FromResult(Value); }
}
