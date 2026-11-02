using System.Net;
using System.Text.Json.Nodes;
using doc_reader.Api.Fixtures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Xunit;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class FixtureEndpointHttpTests
{
    [Fact]
    public async Task Api_reference_lists_every_controller_operation_and_its_implementation_status()
    {
        await using var host = await TestHost.StartAsync();
        var reference = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", "Api.md"));
        foreach (var version in new[] { "v1", "fixtures" })
        {
            var document = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/" + version + ".json"))!;
            foreach (var path in document["paths"]!.AsObject())
                foreach (var method in path.Value!.AsObject())
                    Assert.Contains("| " + method.Key.ToUpperInvariant() + " | `" + path.Key + "` |", reference);
        }
    }

    [Fact]
    public async Task Every_stub_is_registered_and_published_separately_from_implemented_api()
    {
        await using var host = await TestHost.StartAsync();
        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<FixtureEndpointAttribute>() is not null).ToArray();
        Assert.Equal(3, endpoints.Length);
        var text = await host.Client.GetStringAsync("/openapi/fixtures.json");
        Assert.Empty(OpenApiDocument.Parse(text).Diagnostic!.Errors);
        var document = JsonNode.Parse(text)!;
        var operations = document["paths"]!.AsObject().SelectMany(path => path.Value!.AsObject().Select(operation => operation.Value!)).ToArray();
        Assert.Equal(endpoints.Length, operations.Length);
        foreach (var endpoint in endpoints)
        {
            var id = endpoint.Metadata.GetMetadata<FixtureEndpointAttribute>()!.OperationId;
            var operation = Assert.Single(operations, value => value["operationId"]!.GetValue<string>() == id);
            Assert.Equal("fixture", operation["x-implementation"]!.GetValue<string>());
            Assert.NotNull(operation["responses"]!["501"]);
        }
        var directory = Path.Combine(AppContext.BaseDirectory, "OpenApi");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "fixtures.json"), text);
    }

    [Fact]
    public async Task All_saved_scenarios_are_served_through_real_routes_with_current_correlation_and_without_cookie_replay()
    {
        await using var host = await EnabledHost();
        await host.LoginAsync();
        var scenarios = ReadScenarios();
        var schemaDocument = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/fixtures.json"))!;
        var operations = schemaDocument["paths"]!.AsObject().SelectMany(path => path.Value!.AsObject().Select(operation => operation.Value!))
            .ToDictionary(operation => operation["operationId"]!.GetValue<string>());
        var successes = scenarios.Where(value => value["id"]!.GetValue<string>().EndsWith(".success", StringComparison.Ordinal))
            .ToDictionary(value => value["operationId"]!.GetValue<string>());
        foreach (var scenario in scenarios)
        {
            var id = scenario["id"]!.GetValue<string>();
            host.Client.DefaultRequestHeaders.Remove("X-Fixture-Scenario");
            host.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", id);
            var request = successes[scenario["operationId"]!.GetValue<string>()]["request"]!;
            using var response = await host.SendAsync(new HttpMethod(request["method"]!.GetValue<string>()),
                request["path"]!.GetValue<string>(), request["body"]?.ToJsonString());
            var expected = scenario["response"]!;
            var operation = operations[scenario["operationId"]!.GetValue<string>()];
            if (request["body"] is JsonNode payload)
                HttpContractSchema.AssertValid(HttpContractSchema.BuildSchema(schemaDocument,
                    operation["requestBody"]!["content"]!["application/json"]!["schema"]!), payload);
            Assert.True((int)response.StatusCode == expected["status"]!.GetValue<int>(), id + ": " + await response.Content.ReadAsStringAsync());
            Assert.Equal("fixture", response.Headers.GetValues("X-API-Implementation").Single());
            Assert.Equal(host.RequestId, response.Headers.GetValues("X-Request-ID").Single());
            Assert.False(response.Headers.Contains("Set-Cookie"));
            var text = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != HttpStatusCode.NoContent)
            {
                var mediaType = response.Content.Headers.ContentType!.MediaType!;
                var schema = operation["responses"]![((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture)]!["content"]![mediaType]!["schema"]!;
                HttpContractSchema.AssertValid(HttpContractSchema.BuildSchema(schemaDocument, schema),
                    mediaType == "text/plain" ? JsonValue.Create(text) : JsonNode.Parse(text));
            }
            if (response.Content.Headers.ContentType?.MediaType == "text/plain")
                Assert.Equal(expected["body"]!.GetValue<string>(), text);
            else
            {
                var body = expected["body"]?.DeepClone();
                if (body is JsonObject problem && (int)response.StatusCode >= 400) problem["requestId"] = host.RequestId;
                Assert.True(JsonNode.DeepEquals(body, text.Length == 0 ? null : JsonNode.Parse(text)), id);
            }
        }
        Assert.Equal(3, scenarios.Length);
        Assert.Empty(host.State.Chats);
    }

    [Fact]
    public async Task Default_mode_returns_501_for_stub_and_404_for_unknown_route()
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        using var stub = await host.SendAsync(HttpMethod.Get, "/api/admin/settings");
        Assert.Equal(HttpStatusCode.NotImplemented, stub.StatusCode);
        var body = JsonNode.Parse(await stub.Content.ReadAsStringAsync())!;
        Assert.Equal("not_implemented", body["code"]!.GetValue<string>());
        Assert.Equal(host.RequestId, body["requestId"]!.GetValue<string>());
        foreach (var scenario in ReadScenarios().Where(value => value["id"]!.GetValue<string>().EndsWith(".success", StringComparison.Ordinal)))
        {
            var request = scenario["request"]!;
            using var response = await host.SendAsync(new HttpMethod(request["method"]!.GetValue<string>()),
                request["path"]!.GetValue<string>(), request["body"]?.ToJsonString());
            Assert.True(response.StatusCode == HttpStatusCode.NotImplemented, scenario["operationId"]!.GetValue<string>());
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal("stub", response.Headers.GetValues("X-API-Implementation").Single());
        }
        using var unknown = await host.SendAsync(HttpMethod.Get, "/api/no-such-operation");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task Authentication_permissions_csrf_validation_and_real_chat_are_preserved()
    {
        await using var host = await EnabledHost();
        using var anonymous = await host.SendAsync(HttpMethod.Get, "/api/agents");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await host.LoginAsync("user");
        using var forbidden = await host.SendAsync(HttpMethod.Get, "/api/admin/agents");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var csrf = await host.SendAsync(HttpMethod.Post, "/api/agent-chats", "{}", csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        using var validation = await host.SendAsync(HttpMethod.Post, "/api/agent-chats", "{}");
        Assert.Equal(HttpStatusCode.BadRequest, validation.StatusCode);
        using var download = await host.SendAsync(HttpMethod.Get, "/api/documents/00000000-0000-0000-0000-000000000000/download");
        Assert.Equal(HttpStatusCode.BadRequest, download.StatusCode);
        Assert.Equal("application/problem+json", download.Content.Headers.ContentType!.MediaType);
        await host.CreateChatAsync();
        Assert.Single(host.State.Chats);
        await using var administrator = await EnabledHost();
        await administrator.LoginAsync();
        administrator.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", "AdminAgents_List.success");
        using var other = await administrator.SendAsync(HttpMethod.Get, "/api/admin/settings");
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
    }

    private static Task<TestHost> EnabledHost() => TestHost.StartAsync(configureServices:
        services => services.AddSingleton(new ApiFixtureOptions(true)));

    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("knowledge_admin")]
    [InlineData("admin")]
    [InlineData("auditor")]
    public async Task Role_boundaries_also_apply_to_fixture_responses(string role)
    {
        await using var host = await EnabledHost();
        await host.LoginAsync(role);
        foreach (var (path, allowed) in new[]
        {
            ("/api/agents", role != "auditor"),
            ("/api/admin/agents", role == "admin"),
            ("/api/admin/groups", role == "admin"),
            ("/api/admin/settings", role == "admin"),
            ("/api/admin/knowledge-sources", role is "admin" or "knowledge_admin"),
            ("/api/admin/audit-events", role is "admin" or "auditor")
        })
        {
            using var response = await host.SendAsync(HttpMethod.Get, path);
            Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
        }
        if (role != "admin")
        {
            using var access = await host.SendAsync(HttpMethod.Put, "/api/admin/audit-events/80000000-0000-0000-0000-000000000001/access",
                "{\"access\":{\"userIds\":[],\"groupIds\":[]}}");
            Assert.Equal(HttpStatusCode.Forbidden, access.StatusCode);
        } // Actual admin success is checked with PostgreSQL, not a fixture response.
        using var source = await host.SendAsync(HttpMethod.Post, "/api/admin/knowledge-sources", "{}");
        Assert.Equal(role == "admin" ? HttpStatusCode.BadRequest : HttpStatusCode.Forbidden, source.StatusCode);
    }

    private static JsonNode[] ReadScenarios() => new[] { "planned-api.json", "management-api.json" }.SelectMany(name =>
    {
        using var stream = typeof(ApiFixtureResponses).Assembly.GetManifestResourceStream("Fixtures." + name)!;
        return JsonNode.Parse(stream)!["scenarios"]!.AsArray().Select(value => value!).ToArray();
    }).Where(value => value["operationId"]!.GetValue<string>() is not ("AdminUsers_SetRole" or "AdminGroups_SetMembers" or "AdminDocuments_SetAccess" or "AuditEvents_SetAccess" or "Documents_List" or "Documents_Get" or "Documents_Download" or "Agents_List" or "Agents_Get" or "AgentChats_Create" or "AgentChats_List" or "AgentChats_Get" or "AgentChats_Rename" or "AgentChats_Delete" or "AgentChats_Export" or "AgentMessages_List" or "AdminAgents_List" or "AdminAgents_Create" or "AdminAgents_Get" or "AdminAgents_Update" or "AdminAgents_Delete" or "AdminAgents_Versions" or "AdminAgents_GetVersion" or "AgentMessages_Send" or "AdminKnowledgeSources_List" or "AdminKnowledgeSources_Create" or "AdminKnowledgeSources_Get" or "AdminKnowledgeSources_Update" or "AdminKnowledgeSources_Delete" or "Jobs_List" or "Jobs_Get" or "AdminJobs_Create" or "AdminJobs_Retry" or "AuditEvents_List" or "AuditEvents_Get" or "AdminGroups_List" or "AdminGroups_Create" or "AdminGroups_Get" or "AdminGroups_Update" or "AdminGroups_Delete" or "AdminRoles_List" or "AdminDocuments_List" or "AdminDocuments_Get" or "AdminDocuments_Register" or "AdminDocuments_SetEnabled" or "AdminDocuments_SetSources" or "AdminDocuments_Refresh" or "AdminDocuments_RemoveIndex")).ToArray();

}
