using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using doc_reader.Api.Configuration;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Health;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Xunit;

namespace doc_reader.Tests;

public sealed class ProxyDeploymentTests
{
    [Theory]
    [InlineData("172.29.244.5", true, true)]
    [InlineData("203.0.113.5", false, true)]
    [InlineData("172.29.244.5", false, false)]
    public async Task ProxyTrustControlsHttpsAndClientIpWithoutLosingErrorContract(string proxyAddress, bool trusted, bool includeClientIp)
    {
        var directory = Path.Combine(Path.GetTempPath(), "geo-ai-proxy-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var builder = CreateBuilder(directory, "172.29.244.0/24");
            await using var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(proxyAddress);
                await next(context);
            });
            app.UseBackend();
            app.MapGet("/deployment", async (HttpContext context) =>
            {
                await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                    new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "test-user")], "test")));
                return Results.Json(new { context.Request.Scheme, Address = context.Connection.RemoteIpAddress!.ToString() });
            }).AllowAnonymous();
            app.MapGet("/failure", (Func<IResult>)(() => throw new InvalidOperationException("SYNTHETIC_SECRET"))).AllowAnonymous();
            await app.StartAsync();
            using var client = app.GetTestClient();
            if (includeClientIp) client.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.17");
            client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
            client.DefaultRequestHeaders.Add("X-Request-ID", "proxy-merge-check");

            using var response = await client.GetAsync("/deployment");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<ConnectionInfo>();
            Assert.Equal(trusted ? "https" : "http", body!.Scheme);
            Assert.Equal(trusted ? "198.51.100.17" : proxyAddress, body.Address);
            Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("doc-reader.session=") && cookie.Contains("secure", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("proxy-merge-check", response.Headers.GetValues("X-Request-ID").Single());

            using var failure = await client.GetAsync("/failure");
            Assert.Equal(HttpStatusCode.InternalServerError, failure.StatusCode);
            Assert.Equal("application/problem+json", failure.Content.Headers.ContentType!.MediaType);
            var error = await failure.Content.ReadAsStringAsync();
            Assert.Contains("proxy-merge-check", error);
            Assert.DoesNotContain("SYNTHETIC_SECRET", error);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("SYNTHETIC_SECRET")]
    [InlineData(", ,")]
    public void InvalidProxyConfigurationIsSanitized(string networks)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => CreateBuilder(Path.GetTempPath(), networks));
        Assert.Contains("TRUSTED_PROXY_NETWORKS", error.Message);
        Assert.DoesNotContain("SYNTHETIC_SECRET", error.ToString());
    }

    private static WebApplicationBuilder CreateBuilder(string directory, string networks)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production", ContentRootPath = directory });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["TRUSTED_PROXY_NETWORKS"] = networks;
        builder.Configuration["AUTH_REQUIRE_HTTPS"] = "true";
        var options = BackendOptions.Read(builder.Configuration, directory);
        builder.AddBackend("Host=127.0.0.1;Database=unused;Username=test", options,
            HealthProbeOptions.FromConfiguration(builder.Configuration, options.Endpoints));
        return builder;
    }

    private sealed record ConnectionInfo(string Scheme, string Address);
}
