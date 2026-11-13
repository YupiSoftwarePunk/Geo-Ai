using System.Net;
using System.Text.Json.Nodes;
using doc_reader.Api.Fixtures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;
namespace doc_reader.Tests;

public sealed class FixtureEndpointHttpTests
{
    [Fact]
    public async Task EveryControllerOperationIsPublishedAndNoFixtureRoutesRemain()
    {
        await using var host = await Host.StartAsync();
        Assert.DoesNotContain(host.Services.GetRequiredService<EndpointDataSource>().Endpoints, endpoint => endpoint.Metadata.GetMetadata<FixtureEndpointAttribute>() is not null);
        var reference = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", "Api.md"));
        var current = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        var count = 0;
        foreach (var path in current["paths"]!.AsObject()) foreach (var method in path.Value!.AsObject())
            { Assert.Contains("| " + method.Key.ToUpperInvariant() + " | `" + path.Key + "` |", reference); count++; }
        Assert.Equal(91, count);
        var legacy = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/fixtures.json"))!;
        Assert.True(legacy["paths"] is null || legacy["paths"]!.AsObject().Count == 0);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FixtureModeAndScenarioHeadersCannotReplaceRealSettingsOrStatus(bool enabled)
    {
        await using var host = await Host.StartAsync(configureServices: services => services.AddSingleton(new ApiFixtureOptions(enabled)));
        await host.LoginAsync(); host.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", "AdminSettings_Get.success");
        foreach (var path in new[] { "/api/admin/settings", "/api/admin/status" })
        { using var response = await host.SendAsync(HttpMethod.Get, path); Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.False(response.Headers.Contains("X-API-Implementation")); }
        using var invalid = await host.SendAsync(HttpMethod.Put, "/api/admin/settings", "{}"); Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var missing = await host.SendAsync(HttpMethod.Get, "/api/no-such-operation"); Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
