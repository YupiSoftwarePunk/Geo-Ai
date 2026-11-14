using doc_reader.Api.Errors;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.RateLimiting;
using doc_reader.Api.Controllers;
using doc_reader.Api.Middleware;
using doc_reader.Infrastructure.Health;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace doc_reader.Tests;

public sealed class HealthAndRequestDiagnosticsTests
{
    [Fact]
    public async Task ReadinessDeadlineReturns503WhenAProbeIgnoresCancellation()
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();
        var controller = new HealthController(new HungHealthService(), new HealthProbeOptions(new Uri("http://localhost"), new Uri("http://localhost"), TimeSpan.FromMilliseconds(50)))
        { ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = context } };
        await controller.Ready(default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(503, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var json = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("dependencies_unavailable", json.RootElement.GetProperty("code").GetString());
    }

    private sealed class HungHealthService : HealthCheckService
    {
        public override Task<HealthReport> CheckHealthAsync(Func<HealthCheckRegistration, bool>? predicate, CancellationToken cancellationToken = default) =>
            new TaskCompletionSource<HealthReport>().Task;
    }
    [Theory]
    [InlineData(HealthStatus.Healthy, 200)]
    [InlineData(HealthStatus.Degraded, 503)]
    [InlineData(HealthStatus.Unhealthy, 503)]
    public async Task ReadinessMapsStatusAndHidesSensitiveDiagnostics(HealthStatus status, int code)
    {
        await using var app = await StartAsync(status);
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/health/ready");
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(code, (int)response.StatusCode);
        Assert.DoesNotContain("SYNTHETIC_SECRET", body);
        Assert.DoesNotContain("11435", body);
        Assert.DoesNotContain("internal-model", body);
        using var json = JsonDocument.Parse(body);
        Assert.False(json.RootElement.TryGetProperty("results", out _));
        Assert.Equal(status.ToString(), json.RootElement.GetProperty(code == 200 ? "status" : "healthStatus").GetString());
        if (code == 503)
        {
            Assert.Equal("dependencies_unavailable", json.RootElement.GetProperty("code").GetString());
            Assert.Equal(503, json.RootElement.GetProperty("status").GetInt32());
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        }
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), json.RootElement.GetProperty("requestId").GetString());
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task LiveNeverRunsDependencyChecksAndIsAnonymous()
    {
        await using var app = await StartAsync(HealthStatus.Unhealthy);
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, app.Services.GetRequiredService<ProbeCounter>().Calls);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.TryGetProperty("results", out _));
    }

    [Theory]
    [InlineData("/health/live", 200)]
    [InlineData("/reject", 400)]
    [InlineData("/private", 401)]
    [InlineData("/admin", 403)]
    [InlineData("/unknown", 404)]
    [InlineData("/limited", 429)]
    [InlineData("/throw", 500)]
    public async Task RequestIdSurvivesEarlyResponsesAndErrors(string route, int code)
    {
        await using var app = await StartAsync(HealthStatus.Healthy);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Request-ID", "audit.request_123-abc");
        if (route == "/admin") client.DefaultRequestHeaders.Add("X-Test-User", "user");
        if (route == "/limited") { using var first = await client.GetAsync(route); }
        using var response = await client.GetAsync(route);
        Assert.Equal(code, (int)response.StatusCode);
        Assert.Equal("audit.request_123-abc", response.Headers.GetValues("X-Request-ID").Single());
        Assert.True(response.Headers.CacheControl!.NoStore);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SYNTHETIC_SECRET", body);
        if (code == 500)
        {
            using var json = JsonDocument.Parse(body);
            Assert.Equal("audit.request_123-abc", json.RootElement.GetProperty("requestId").GetString());
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("contains spaces")]
    [InlineData("injection\"value")]
    [InlineData("кириллица")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task InvalidIdsAreReplaced(string value)
    {
        await using var app = await StartAsync(HealthStatus.Healthy);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Request-ID", value);
        using var response = await client.GetAsync("/health/live");
        Assert.True(Guid.TryParseExact(response.Headers.GetValues("X-Request-ID").Single(), "N", out _));
    }

    [Fact]
    public async Task MissingIdsAreUniqueAndMultipleIdsAreRejected()
    {
        await using var app = await StartAsync(HealthStatus.Healthy);
        using var client = app.GetTestClient();
        using var first = await client.GetAsync("/health/live");
        using var second = await client.GetAsync("/health/live");
        Assert.NotEqual(first.Headers.GetValues("X-Request-ID").Single(), second.Headers.GetValues("X-Request-ID").Single());
        client.DefaultRequestHeaders.Add("X-Request-ID", new[] { "one", "two" });
        using var third = await client.GetAsync("/health/live");
        Assert.True(Guid.TryParseExact(third.Headers.GetValues("X-Request-ID").Single(), "N", out _));
    }

    private static async Task<WebApplication> StartAsync(HealthStatus status)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(HealthController).Assembly).AddApiErrors();
        builder.Services.AddSingleton(new HealthProbeOptions(new Uri("http://localhost"), new Uri("http://localhost"), TimeSpan.FromSeconds(2)));
        builder.Services.AddSingleton<ProbeCounter>();
        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
            .Add(new HealthCheckRegistration("internal-model-11435", provider => new ControlledCheck(provider.GetRequiredService<ProbeCounter>(), status), null, ["ready"]));
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.AddPolicy("one", _ => RateLimitPartition.GetFixedWindowLimiter("test", _ =>
                new FixedWindowRateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        var app = builder.Build();
        app.UseMiddleware<RequestDiagnosticsMiddleware>();
        app.UseMiddleware<ApiExceptionMiddleware>();
        app.UseStatusCodePages(context => ApiErrors.WriteAsync(context.HttpContext, ApiErrors.ForStatus(context.HttpContext.Response.StatusCode)));
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapControllers();
        app.MapGet("/reject", () => Results.BadRequest());
        app.MapGet("/private", () => Results.Ok()).RequireAuthorization();
        app.MapGet("/admin", () => Results.Ok()).RequireAuthorization(new AuthorizeAttribute { Roles = "admin" });
        app.MapGet("/limited", () => Results.Ok()).RequireRateLimiting("one");
        app.MapGet("/throw", (Func<IResult>)(() => throw new InvalidOperationException("SYNTHETIC_SECRET")));
        await app.StartAsync();
        return app;
    }

    private sealed class ProbeCounter { public int Calls; }
    private sealed class ControlledCheck(ProbeCounter counter, HealthStatus status) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            counter.Calls++;
            return Task.FromResult(new HealthCheckResult(status, "SYNTHETIC_SECRET", new Exception("SYNTHETIC_SECRET"),
                new Dictionary<string, object> { ["secret"] = "SYNTHETIC_SECRET" }));
        }
    }

    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(
            Request.Headers.ContainsKey("X-Test-User")
                ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "test")], "test")), "test"))
                : AuthenticateResult.NoResult());
    }
}
