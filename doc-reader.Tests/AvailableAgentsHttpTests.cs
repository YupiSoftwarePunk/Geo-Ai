using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using doc_reader.Api.Fixtures;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Errors;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class AvailableAgentsHttpTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealAgentReadsAndCreationNeverReplayFixtures(bool enabled)
    {
        await using var host = await TestHost.StartAsync(configureServices: services => services.AddSingleton(new ApiFixtureOptions(enabled)));
        await host.LoginAsync("user");
        host.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", "Agents_List.success");
        using var list = await host.SendAsync(HttpMethod.Get, "/api/agents?limit=1");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Empty((await list.Content.ReadFromJsonAsync<AgentResponse[]>())!);
        Assert.Equal("false", list.Headers.GetValues("X-Has-More").Single());
        Assert.False(list.Headers.Contains("X-API-Implementation"));
        const string agentId = "30000000-0000-0000-0000-000000000001";
        using var detail = await host.SendAsync(HttpMethod.Get, "/api/agents/" + agentId);
        Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        using var create = await host.SendAsync(HttpMethod.Post, "/api/agent-chats", $$"""{"agentId":"{{agentId}}","title":"test"}""");
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        Assert.Equal("not_found", (await create.Content.ReadFromJsonAsync<ApiErrorResponse>())!.Code);
        Assert.Empty(host.State.Chats);
        Assert.Equal(0, host.Generator.Calls);
        var schema = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        Assert.NotNull(schema["paths"]!["/api/agents"]!["get"]);
        Assert.NotNull(schema["paths"]!["/api/agent-chats"]!["post"]!["responses"]!["201"]!["headers"]!["Location"]);
        var fixtures = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/fixtures.json"))!;
        Assert.Null(fixtures["paths"]!["/api/agents"]);
        Assert.Null(fixtures["paths"]!["/api/agent-chats"]);
        Assert.NotNull(fixtures["paths"]!["/api/agent-chats/{chatId}/messages"]!["post"]);
        Assert.Null(fixtures["paths"]!["/api/agent-chats/{chatId}/messages"]!["get"]);
    }
}
