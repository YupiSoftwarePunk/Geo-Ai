using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using doc_reader.Api.OpenApi;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Xunit;
using static doc_reader.Tests.HttpContractSchema;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class PlannedHttpContractTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    [Fact]
    public async Task Planned_contract_and_fixtures_are_complete_typed_and_registered_as_stubs()
    {
        await using var host = await TestHost.StartAsync(configureServices: PlannedApiContract.AddDocument);
        var provider = host.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>(PlannedApiContract.DocumentName);
        var openApi = await provider.GetOpenApiDocumentAsync();
        var document = JsonNode.Parse(await openApi.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1))!;
        var parsed = OpenApiDocument.Parse(document.ToJsonString());
        Assert.NotNull(parsed.Diagnostic);
        Assert.Empty(parsed.Diagnostic.Errors);
        Assert.Equal("planned", document["x-availability"]!.GetValue<string>());
        var current = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        var routes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(endpoint => "/" + endpoint.RoutePattern.RawText!.Trim('/')).ToArray();
        foreach (var item in PlannedApiContract.Operations)
        {
            Assert.Contains(item.Path, routes);
            var implemented = current["paths"]![item.Path]?[item.Method.ToLowerInvariant()];
            if (item.Id is "AdminUsers_SetRole" or "AdminDocuments_SetAccess" or "Documents_List" or "Documents_Get" or "Documents_Download" or "Agents_List" or "Agents_Get" or "AgentChats_Create" or "AgentChats_List" or "AgentChats_Get" or "AgentChats_Rename" or "AgentChats_Delete" or "AgentChats_Export" or "AgentMessages_List" or "AdminAgents_List" or "AdminAgents_Create" or "AdminAgents_Get" or "AdminAgents_Update" or "AgentMessages_Send" or "Jobs_List" or "Jobs_Get" or "AdminJobs_Retry" or "AuditEvents_List" or "AuditEvents_Get" or "AdminRoles_List" or "AdminDocuments_List" or "AdminDocuments_Get" or "AdminDocuments_Register" or "AdminDocuments_SetEnabled" or "AdminDocuments_SetSources" or "AdminDocuments_Refresh" or "AdminDocuments_RemoveIndex") Assert.NotNull(implemented);
            else Assert.Null(implemented);
            var operation = document["paths"]![item.Path]![item.Method.ToLowerInvariant()]!;
            Assert.Equal(item.Id, operation["operationId"]!.GetValue<string>());
            Assert.Equal("planned", operation["x-availability"]!.GetValue<string>());
            Assert.Contains("НЕ РЕАЛИЗОВАНО", operation["description"]!.GetValue<string>());
            var security = operation["security"]![0]!;
            Assert.NotNull(security["SessionCookie"]);
            if (item.Method != "GET") { Assert.NotNull(security["CsrfToken"]); Assert.NotNull(security["CsrfCookie"]); }
            if (item.Admin) Assert.NotNull(operation["responses"]!["403"]);
        }
        foreach (var schema in document["components"]!["schemas"]!.AsObject()) BuildSchema(document, schema.Value!);
        var fixtures = PlannedHttpFixtures.Create(document);
        var ids = new HashSet<string>();
        foreach (var scenario in fixtures["scenarios"]!.AsArray())
        {
            Assert.True(ids.Add(scenario!["id"]!.GetValue<string>()));
            Validate(document, scenario);
        }
        foreach (var item in PlannedApiContract.Operations)
        {
            var operation = document["paths"]![item.Path]![item.Method.ToLowerInvariant()]!;
            foreach (var response in operation["responses"]!.AsObject())
                Assert.Contains(fixtures["scenarios"]!.AsArray(), scenario => scenario!["operationId"]!.GetValue<string>() == item.Id &&
                    scenario["response"]!["status"]!.GetValue<int>() == int.Parse(response.Key, CultureInfo.InvariantCulture));
        }
        Snapshot("planned-openapi.v1.json", document);
        Snapshot("planned-api.json", fixtures);
    }

    [Fact]
    public async Task Every_planned_fixture_can_be_consumed_as_an_http_response_without_backend_endpoints()
    {
        var document = Read("planned-openapi.v1.json");
        foreach (var scenario in Read("planned-api.json")["scenarios"]!.AsArray())
        {
            using var response = await Replay(scenario!);
            Assert.Equal(scenario!["response"]!["status"]!.GetValue<int>(), (int)response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(JsonNode.DeepEquals(scenario["response"]!["body"], text.Length == 0 ? null : JsonNode.Parse(text)), scenario["id"]!.GetValue<string>());
            Validate(document, scenario);
        }
    }

    [Fact]
    public async Task Client_can_select_agent_create_chat_and_read_full_answer_from_http_fixtures()
    {
        var all = Read("planned-api.json");
        var agents = await Body(await Replay(Scenario(all, "Agents_List.success")));
        using var created = await Replay(Scenario(all, "AgentChats_Create.success"),
            new JsonObject { ["agentId"] = agents![0]!["id"]!.GetValue<string>(), ["title"] = "Диалог с агентом" });
        var chat = await Body(created);
        Assert.Equal(agents[0]!["id"]!.GetValue<string>(), chat!["agentId"]!.GetValue<string>());
        Assert.Equal("/api/agent-chats/" + chat["id"]!.GetValue<string>(), created.Headers.Location!.ToString());
        using var answered = await Replay(Scenario(all, "AgentMessages_Send.success"),
            new JsonObject { ["prompt"] = "Привет", ["useDocuments"] = false }, path: created.Headers.Location + "/messages");
        var answer = await Body(answered);
        Assert.Equal("completed", answer!["status"]!.GetValue<string>());
        Assert.Equal(JsonValueKind.String, JsonSerializer.SerializeToElement(answer["id"]).ValueKind);
        using var history = await Replay(Scenario(all, "AgentMessages_List.success"), path: created.Headers.Location + "/messages?limit=1");
        Assert.Equal(answer["id"]!.GetValue<string>(), (await Body(history))![0]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Client_can_retry_failed_indexing_and_follow_location_to_new_queued_job()
    {
        var fixtures = Read("planned-api.json");
        using var failedResponse = await Replay(Scenario(fixtures, "Jobs_Get.failed"));
        var failed = await Body(failedResponse);
        Assert.Equal("failed", failed!["status"]!.GetValue<string>());
        using var retry = await Replay(Scenario(fixtures, "AdminJobs_Retry.success"), new JsonObject { ["jobId"] = failed["id"]!.GetValue<string>() });
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        var next = await Body(retry);
        Assert.NotEqual(failed["id"]!.GetValue<string>(), next!["id"]!.GetValue<string>());
        Assert.Equal(failed["attempt"]!.GetValue<int>() + 1, next["attempt"]!.GetValue<int>());
        using var poll = await Replay(Scenario(fixtures, "Jobs_Get.retry-queued"), path: retry.Headers.Location!.ToString());
        Assert.Equal(next["id"]!.GetValue<string>(), (await Body(poll))!["id"]!.GetValue<string>());
    }

    [Fact]
    public void Planned_schema_covers_required_nullable_enum_and_lossless_id_shapes()
    {
        var document = Read("planned-openapi.v1.json");
        var schemas = document["components"]!["schemas"]!;
        Assert.False(IsValid(BuildSchema(document, schemas["CreateAgentChatRequest"]!), new JsonObject()));
        Assert.False(IsValid(BuildSchema(document, schemas["CreateAgentChatRequest"]!), new JsonObject { ["agentId"] = Guid.Empty.ToString() }));
        AssertValid(BuildSchema(document, schemas["CreateAgentChatRequest"]!), new JsonObject { ["agentId"] = PlannedHttpFixtures.AgentId });
        var job = Scenario(Read("planned-api.json"), "Jobs_Get.queued")["response"]!["body"]!.DeepClone();
        AssertValid(BuildSchema(document, schemas["ProcessingJobResponse"]!), job);
        job["warnings"] = new JsonArray((JsonNode?)null);
        Assert.False(IsValid(BuildSchema(document, schemas["ProcessingJobResponse"]!), job));
        job["warnings"] = new JsonArray();
        job["status"] = "not_a_status";
        Assert.False(IsValid(BuildSchema(document, schemas["ProcessingJobResponse"]!), job));
        var message = Scenario(Read("planned-api.json"), "AgentMessages_Send.success")["response"]!["body"]!.DeepClone();
        message["id"] = 9007199254740993L;
        Assert.False(IsValid(BuildSchema(document, schemas["ChatMessageResponse"]!), message));
        var enabled = BuildSchema(document, schemas["SetDocumentEnabledRequest"]!);
        Assert.False(IsValid(enabled, new JsonObject()));
        AssertValid(enabled, new JsonObject { ["isEnabled"] = false });
    }

    private static void Validate(JsonNode document, JsonNode scenario)
    {
        Assert.Equal("planned", scenario["availability"]!.GetValue<string>());
        var request = scenario["request"]!;
        var operation = document["paths"]![scenario["routeTemplate"]!.GetValue<string>()]![request["method"]!.GetValue<string>().ToLowerInvariant()]!;
        Assert.Equal(operation["operationId"]!.GetValue<string>(), scenario["operationId"]!.GetValue<string>());
        var response = scenario["response"]!;
        var status = response["status"]!.GetValue<int>();
        var definition = operation["responses"]![status.ToString(CultureInfo.InvariantCulture)]!;
        Assert.Equal(request["headers"]!["X-Request-ID"]!.GetValue<string>(), response["headers"]!["X-Request-ID"]!.GetValue<string>());
        if (status == 204) { Assert.Null(response["body"]); Assert.Null(response["headers"]!["Content-Type"]); return; }
        var contentType = response["headers"]!["Content-Type"]!.GetValue<string>();
        var responseSchema = BuildSchema(document, definition["content"]![contentType]!["schema"]!);
        var evaluation = responseSchema.Evaluate(JsonSerializer.SerializeToElement(response["body"]), new global::Json.Schema.EvaluationOptions { OutputFormat = global::Json.Schema.OutputFormat.List });
        Assert.True(evaluation.IsValid, scenario["id"] + ": " + JsonSerializer.Serialize(evaluation));
        if (status < 400 && request["body"] is JsonNode body)
        {
            AssertValid(BuildSchema(document, operation["requestBody"]!["content"]!["application/json"]!["schema"]!), body);
            var type = PlannedApiContract.Operations.Single(item => item.Id == scenario["operationId"]!.GetValue<string>()).Request!;
            Assert.NotNull(JsonSerializer.Deserialize(body.ToJsonString(), type, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true }));
        }
        if (status < 400)
        {
            var type = PlannedApiContract.Operations.Single(item => item.Id == scenario["operationId"]!.GetValue<string>()).Response!;
            Assert.NotNull(JsonSerializer.Deserialize(response["body"]!.ToJsonString(), type, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true }));
        }
        foreach (var header in definition["headers"]!.AsObject())
        {
            if (response["headers"]![header.Key] is not JsonNode value) continue;
            var schema = header.Value!["schema"]!;
            JsonNode typed = schema["type"]!.GetValue<string>() switch
            {
                "integer" => JsonValue.Create(int.Parse(value.GetValue<string>(), CultureInfo.InvariantCulture))!,
                "boolean" => JsonValue.Create(bool.Parse(value.GetValue<string>()))!,
                _ => value
            };
            AssertValid(BuildSchema(document, schema), typed);
        }
        if (status >= 400)
        {
            Assert.Equal("application/problem+json", contentType);
            var error = response["body"]!;
            Assert.Equal(status, error["status"]!.GetValue<int>());
            Assert.Equal(response["headers"]!["X-Request-ID"]!.GetValue<string>(), error["requestId"]!.GetValue<string>());
            Assert.Equal("urn:doc-reader:error:" + error["code"]!.GetValue<string>(), error["type"]!.GetValue<string>());
            Assert.Contains(error["code"]!.GetValue<string>(), definition["description"]!.GetValue<string>().Split(" / "));
            foreach (var key in new[] { "detail", "exception", "stackTrace", "traceId" }) Assert.Null(error[key]);
        }
    }

    private static void Snapshot(string name, JsonNode generated)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", name);
        if (Environment.GetEnvironmentVariable("GEO_AI_UPDATE_PLANNED_CONTRACT") == "1")
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "doc-reader.slnx"))) root = root.Parent;
            Assert.NotNull(root);
            path = name == "planned-api.json"
                ? Path.Combine(root.FullName, "doc-reader", "Fixtures", name)
                : Path.Combine(root.FullName, "doc-reader.Tests", "Fixtures", "HTTP", name);
            File.WriteAllText(path, generated.ToJsonString(Json) + Environment.NewLine);
        }
        Assert.True(File.Exists(path), "Generate the planned contract using the documented explicit update command.");
        Assert.True(JsonNode.DeepEquals(generated, JsonNode.Parse(File.ReadAllText(path))), "Planned contract drifted: " + name);
    }

    private static JsonNode Read(string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", name)))!;
    private static JsonNode Scenario(JsonNode fixtures, string id) => fixtures["scenarios"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == id)!;
    private static async Task<JsonNode?> Body(HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync());

    private static async Task<HttpResponseMessage> Replay(JsonNode scenario, JsonNode? body = null, string? path = null)
    {
        using var client = new HttpClient(new ScenarioTransport(scenario)) { BaseAddress = new Uri("http://fixture.invalid") };
        var expected = scenario["request"]!;
        using var request = new HttpRequestMessage(new HttpMethod(expected["method"]!.GetValue<string>()), path ?? expected["path"]!.GetValue<string>());
        if ((body ?? expected["body"]) is JsonNode payload) request.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        foreach (var header in expected["headers"]!.AsObject())
        {
            if (header.Key == "Content-Type") request.Content!.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(header.Value!.GetValue<string>());
            else request.Headers.TryAddWithoutValidation(header.Key, header.Value!.GetValue<string>());
        }
        return await client.SendAsync(request);
    }

    private sealed class ScenarioTransport(JsonNode scenario) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var expected = scenario["request"]!;
            Assert.Equal(expected["method"]!.GetValue<string>(), request.Method.Method);
            Assert.Equal(expected["path"]!.GetValue<string>(), request.RequestUri!.PathAndQuery);
            foreach (var header in expected["headers"]!.AsObject())
            {
                var present = request.Headers.TryGetValues(header.Key, out var values) || request.Content?.Headers.TryGetValues(header.Key, out values) == true;
                Assert.True(present, header.Key);
                Assert.Equal(header.Value!.GetValue<string>(), string.Join(", ", values!));
            }
            if (expected["body"] is not null) Assert.True(JsonNode.DeepEquals(expected["body"], JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))));
            var stored = scenario["response"]!;
            var response = new HttpResponseMessage((HttpStatusCode)stored["status"]!.GetValue<int>())
            {
                Content = new ByteArrayContent(stored["body"] is null ? [] : Encoding.UTF8.GetBytes(stored["body"]!.ToJsonString()))
            };
            foreach (var header in stored["headers"]!.AsObject())
                if (!response.Headers.TryAddWithoutValidation(header.Key, header.Value!.GetValue<string>())) response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value!.GetValue<string>());
            return response;
        }
    }
}
