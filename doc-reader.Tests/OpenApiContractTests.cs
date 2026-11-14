using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.Json;
using doc_reader.Application.Options;
using static doc_reader.Tests.HttpContractSchema;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Xunit;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class OpenApiContractTests
{
    [Fact]
    public async Task Job_contract_describes_the_connected_worker_and_asynchronous_result()
    {
        await using var host = await TestHost.StartAsync();
        var document = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        var description = document["paths"]!["/api/admin/jobs"]!["post"]!["description"]!.GetValue<string>();
        Assert.Contains("фоновый обработчик индексирует подготовленные фрагменты", description);
        Assert.Contains("202 не означает завершённую индексацию", description);
        Assert.DoesNotContain("фоновый обработчик пока не подключён", description);
    }

    [Fact]
    public async Task Conditional_administration_schemas_accept_optional_null_and_reject_invalid_expected_state()
    {
        await using var host = await TestHost.StartAsync();
        var document = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        var cases = new[]
        {
            ("/api/admin/users/{userId}/role", """{"roleId":"user"}""", "expectedRoleId", (JsonNode?)JsonValue.Create("unknown")),
            ("/api/admin/groups/{groupId}/members", """{"userIds":[]}""", "expectedUserIds", JsonNode.Parse("""["00000000-0000-0000-0000-000000000000"]""")),
            ("/api/admin/agents/{agentId}/access", """{"access":{"userIds":[],"groupIds":[]}}""", "expectedAccess", JsonNode.Parse("""{"userIds":null,"groupIds":[]}""")),
            ("/api/admin/knowledge-sources/{sourceId}/access", """{"access":{"userIds":[],"groupIds":[]}}""", "expectedAccess", JsonNode.Parse("""{"userIds":null,"groupIds":[]}""")),
            ("/api/admin/documents/{documentId}/access", """{"access":{"userIds":[],"groupIds":[]}}""", "expectedAccess", JsonNode.Parse("""{"userIds":null,"groupIds":[]}""")),
            ("/api/admin/audit-events/{eventId}/access", """{"access":{"userIds":[],"groupIds":[]}}""", "expectedAccess", JsonNode.Parse("""{"userIds":null,"groupIds":[]}"""))
        };
        foreach (var (path, json, property, invalid) in cases)
        {
            var operation = document["paths"]![path]!["put"]!;
            Assert.NotNull(operation["responses"]!["409"]);
            var schema = BuildSchema(document, operation["requestBody"]!["content"]!["application/json"]!["schema"]!);
            var body = JsonNode.Parse(json)!;
            AssertValid(schema, body);
            body[property] = null;
            AssertValid(schema, body);
            body[property] = invalid;
            Assert.False(IsValid(schema, body), path);
        }
    }

    [Fact]
    public async Task Department_scope_schema_rejects_ambiguous_shared_department_lists()
    {
        await using var host = await TestHost.StartAsync();
        var document = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        var request = document["paths"]!["/api/admin/documents/{documentId}/departments"]!["put"]!["requestBody"]!["content"]!["application/json"]!["schema"]!;
        var schema = BuildSchema(document, request);
        Assert.True(IsValid(schema, JsonNode.Parse("""{"isSharedAcrossDepartments":true,"departmentIds":[]}""")));
        Assert.True(IsValid(schema, JsonNode.Parse("""{"isSharedAcrossDepartments":false,"departmentIds":["10000000-0000-0000-0000-000000000001"]}""")));
        Assert.True(IsValid(schema, JsonNode.Parse("""{"isSharedAcrossDepartments":false,"departmentIds":[]}""")));
        Assert.False(IsValid(schema, JsonNode.Parse("""{"isSharedAcrossDepartments":true,"departmentIds":["10000000-0000-0000-0000-000000000001"]}""")));
        Assert.False(IsValid(schema, JsonNode.Parse("""{"isSharedAcrossDepartments":false,"departmentIds":["00000000-0000-0000-0000-000000000000"]}""")));
    }

    [Fact]
    public async Task Published_document_matches_controllers_and_is_valid()
    {
        await using var host = await TestHost.StartAsync();
        using var response = await host.Client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // Published in Production, without login or dependencies.
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.Contains("X-Request-ID"));
        var json = await response.Content.ReadAsStringAsync();
        var parsed = OpenApiDocument.Parse(json);
        Assert.NotNull(parsed.Document);
        Assert.NotNull(parsed.Diagnostic);
        Assert.Empty(parsed.Diagnostic.Errors);
        var document = JsonNode.Parse(json)!;
        Assert.Equal("3.1.1", document["openapi"]!.GetValue<string>());
        Assert.Equal("/", document["servers"]![0]!["url"]!.GetValue<string>());

        var actual = host.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items
            .SelectMany(group => group.Items).Where(api => api.ActionDescriptor is ControllerActionDescriptor && api.GroupName != "fixtures")
            .Select(api => api.HttpMethod!.ToLowerInvariant() + " /" + api.RelativePath).Order().ToArray();
        var published = document["paths"]!.AsObject().SelectMany(path => path.Value!.AsObject().Select(operation => operation.Key + " " + path.Key)).Order().ToArray();
        Assert.Equal(actual, published);
        Assert.Equal(94, published.Length);
        var operations = document["paths"]!.AsObject().SelectMany(path => path.Value!.AsObject().Select(operation => operation.Value!)).ToArray();
        Assert.Equal(operations.Length, operations.Select(operation => operation["operationId"]!.GetValue<string>()).Distinct().Count());
        foreach (var operation in operations)
        {
            Assert.False(string.IsNullOrWhiteSpace(operation["summary"]?.GetValue<string>()));
            foreach (var status in operation["responses"]!.AsObject())
            {
                Assert.NotNull(status.Value!["headers"]!["X-Request-ID"]);
                if (int.Parse(status.Key, CultureInfo.InvariantCulture) >= 400)
                    Assert.Equal(new[] { "application/problem+json" }, status.Value["content"]!.AsObject().Select(item => item.Key));
            }
        }
        Assert.DoesNotContain("SYNTHETIC_SECRET", json);
        Assert.DoesNotContain("unused", json);
        Assert.DoesNotContain("/tests/", json);
        Assert.NotNull(document["components"]!["schemas"]!["AgentResponse"]);
        Assert.NotNull(document["components"]!["schemas"]!["AgentConfigurationResponse"]);
        foreach (var schema in document["components"]!["schemas"]!.AsObject()) BuildSchema(document, schema.Value!);

        // Export the tested document for frontend/integration consumers; no database or model process is needed.
        var directory = Path.Combine(AppContext.BaseDirectory, "OpenApi");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "v1.json"), json);
    }

    [Fact]
    public async Task Security_describes_cookie_csrf_and_admin_access()
    {
        await using var host = await TestHost.StartAsync();
        var document = await ReadDocument(host);
        var overview = document["info"]!["description"]!.GetValue<string>();
        Assert.Contains("application/x-ndjson", overview);
        Assert.Contains("агентный чат возвращает JSON", overview);
        var security = document["components"]!["securitySchemes"]!;
        Assert.Equal("cookie", security["SessionCookie"]!["in"]!.GetValue<string>());
        Assert.Equal("doc-reader.session", security["SessionCookie"]!["name"]!.GetValue<string>());
        Assert.Equal("X-CSRF-TOKEN", security["CsrfToken"]!["name"]!.GetValue<string>());
        Assert.Empty(Operation(document, "/api/auth/csrf", "get")["security"]!.AsArray());
        Assert.Empty(Operation(document, "/health/live", "get")["security"]!.AsArray());
        Assert.Equal(new[] { "CsrfCookie", "CsrfToken" }, SecurityKeys(Operation(document, "/api/auth/login", "post")));
        Assert.Equal(new[] { "SessionCookie" }, SecurityKeys(Operation(document, "/api/chats", "get")));
        Assert.Equal(new[] { "CsrfCookie", "CsrfToken", "SessionCookie" }, SecurityKeys(Operation(document, "/api/chats", "post")));
        Assert.Contains("admin", Operation(document, "/api/users", "get")["description"]!.GetValue<string>());
        Assert.NotNull(Operation(document, "/api/users", "get")["responses"]!["403"]);
        Assert.NotNull(Operation(document, "/api/auth/login", "post")["responses"]!["429"]);
        Assert.NotNull(Operation(document, "/api/chats", "post")["responses"]!["201"]!["headers"]!["Location"]);
        Assert.NotNull(Operation(document, "/api/users", "post")["responses"]!["201"]);
        Assert.Null(Operation(document, "/api/users", "post")["responses"]!["200"]);
        Assert.Null(Operation(document, "/api/chats/{chatId}", "delete")["responses"]!["204"]!["content"]);
        var chatId = Parameter(Operation(document, "/api/chats/{chatId}", "get"), "chatId")["schema"]!;
        Assert.Equal("uuid", chatId["format"]!.GetValue<string>());
        Assert.False(IsValid(BuildSchema(document, chatId), JsonValue.Create(Guid.Empty.ToString())));
        AssertValid(BuildSchema(document, chatId), JsonValue.Create(Guid.NewGuid().ToString()));
        Assert.Contains("одного application/json", Operation(document, "/api/chats/{chatId}/messages", "post")["description"]!.GetValue<string>());
        var streamSchema = Operation(document, "/api/chats/{chatId}/messages", "post")["responses"]!["200"]!["content"]!["application/x-ndjson"]!["schema"]!;
        var streamValidator = BuildSchema(document, streamSchema);
        AssertValid(streamValidator, JsonNode.Parse("""{"type":"delta","content":"Привет"}"""));
        Assert.False(IsValid(streamValidator, JsonNode.Parse("""{"type":"delta"}""")));
        Assert.False(IsValid(streamValidator, JsonNode.Parse("""{"type":"unknown","content":"text"}""")));
    }

    [Fact]
    public async Task Agent_configuration_schema_allows_empty_instructions_but_requires_status_and_valid_parameters()
    {
        await using var host = await TestHost.StartAsync();
        var document = await ReadDocument(host);
        var schema = BuildSchema(document, document["paths"]!["/api/admin/agents"]!["post"]!["requestBody"]!["content"]!["application/json"]!["schema"]!);
        var request = PostgresAgentConfigurationTests.Request([], [], []) with { Description = "", SystemInstructions = "" };
        var payload = JsonSerializer.SerializeToNode(request, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        AssertValid(schema, payload);
        var invalid = payload.DeepClone();
        invalid.AsObject().Remove("status");
        Assert.False(IsValid(schema, invalid));
        invalid = payload.DeepClone();
        invalid["model"]!["temperature"] = -1;
        Assert.False(IsValid(schema, invalid));
        invalid = payload.DeepClone();
        invalid["model"]!["contextTokens"] = 0;
        Assert.False(IsValid(schema, invalid));
    }

    [Fact]
    public async Task Pagination_uses_configured_limits_and_preserves_array_responses()
    {
        await using var host = await TestHost.StartAsync(new PaginationOptions(7, 13));
        var document = await ReadDocument(host);
        foreach (var path in new[] { "/api/chats", "/api/chats/{chatId}/messages", "/api/users", "/api/users/{userId}/chats", "/api/users/{userId}/chats/{chatId}/messages" })
        {
            var operation = Operation(document, path, "get");
            var limit = Parameter(operation, "Limit")["schema"]!;
            Assert.Equal(7, limit["default"]!.GetValue<int>());
            Assert.Equal(13, limit["maximum"]!.GetValue<int>());
            var response = operation["responses"]!["200"]!;
            Assert.Equal("array", ResponseSchema(response)["type"]!.GetValue<string>());
            Assert.NotNull(response["headers"]!["X-Page-Limit"]);
            Assert.NotNull(response["headers"]!["X-Has-More"]);
            Assert.NotNull(response["headers"]![path.EndsWith("/messages", StringComparison.Ordinal) ? "X-Next-Cursor" : "X-Next-Offset"]);
        }
    }

    [Fact]
    public async Task Message_ids_and_cursors_reject_precision_loss_and_noncanonical_values()
    {
        await using var host = await TestHost.StartAsync();
        var document = await ReadDocument(host);
        var schemas = new[]
        {
            document["components"]!["schemas"]!["ChatMessageResponse"]!["properties"]!["id"]!,
            Parameter(Operation(document, "/api/chats/{chatId}/messages", "get"), "BeforeMessageId")["schema"]!
        };
        foreach (var schema in schemas)
        {
            var validator = BuildSchema(document, schema);
            foreach (var value in new[] { "1", "9007199254740993", "9223372036854775806", "9223372036854775807" }) AssertValid(validator, JsonValue.Create(value));
            foreach (var value in new[] { "0", "01", "-1", "+1", "1\n", "9223372036854775808", "9999999999999999999" }) Assert.False(IsValid(validator, JsonValue.Create(value)), value);
            Assert.False(IsValid(validator, JsonValue.Create(9007199254740993L)));
        }
    }

    [Fact]
    public async Task Positional_record_validation_defaults_and_nullable_fields_are_described()
    {
        await using var host = await TestHost.StartAsync();
        var document = await ReadDocument(host);
        var schemas = document["components"]!["schemas"]!;
        Assert.Equal("integer", schemas["ApiErrorResponse"]!["properties"]!["status"]!["type"]!.GetValue<string>());
        Assert.Equal("integer", schemas["ChatSummaryResponse"]!["properties"]!["messageCount"]!["type"]!.GetValue<string>());
        var request = BuildSchema(document, schemas["SendChatMessageRequest"]!);
        AssertValid(request, JsonNode.Parse("""{"prompt":"Привет","contextTokens":1024}"""));
        AssertValid(request, JsonNode.Parse("""{"prompt":"Привет","contextTokens":null}"""));
        foreach (var body in new[] { "{}", "{\"prompt\":null}", "{\"prompt\":\"   \"}", "{\"prompt\":\"ok\",\"contextTokens\":1023}", "{\"prompt\":\"ok\",\"contextTokens\":4097}" })
            Assert.False(IsValid(request, JsonNode.Parse(body)), body);
        Assert.True(schemas["SendChatMessageRequest"]!["properties"]!["useDocuments"]!["default"]!.GetValue<bool>());
        Assert.Equal("password", schemas["LoginRequest"]!["properties"]!["password"]!["format"]!.GetValue<string>());
        Assert.True(schemas["LoginRequest"]!["properties"]!["password"]!["writeOnly"]!.GetValue<bool>());
        var createUser = BuildSchema(document, schemas["CreateUserRequest"]!);
        AssertValid(createUser, JsonNode.Parse("""{"username":"reader","password":"test-password-123"}"""));
        Assert.False(IsValid(createUser, JsonNode.Parse("""{"username":"reader\n","password":"test-password-123"}""")));
        Assert.False(IsValid(createUser, JsonNode.Parse("""{"username":"reader","password":"short"}""")));
        Assert.False(IsValid(createUser, JsonNode.Parse("""{"username":"reader","password":"test-password-123","role":"root"}""")));
    }

    [Fact]
    public async Task Actual_successful_responses_match_published_schemas()
    {
        await using var host = await TestHost.StartAsync(failGeneration: false);
        var document = await ReadDocument(host);
        await Check(HttpMethod.Get, "/", "/", 200);
        await Check(HttpMethod.Get, "/health/live", "/health/live", 200);
        await Check(HttpMethod.Get, "/api/auth/csrf", "/api/auth/csrf", 200);
        await host.LoginAsync();
        await Check(HttpMethod.Post, "/api/auth/login", "/api/auth/login", 200, """{"username":"admin","password":"audit-only-password"}""");
        await Check(HttpMethod.Get, "/api/auth/me", "/api/auth/me", 200);
        var chat = await Check(HttpMethod.Post, "/api/chats", "/api/chats", 201, "{}");
        var chatId = chat!["id"]!.GetValue<string>();
        await Check(HttpMethod.Get, "/api/chats", "/api/chats", 200);
        await Check(HttpMethod.Get, "/api/chats/" + chatId, "/api/chats/{chatId}", 200);
        await Check(HttpMethod.Post, $"/api/chats/{chatId}/messages", "/api/chats/{chatId}/messages", 200, """{"prompt":"Привет","useDocuments":false}""");
        await Check(HttpMethod.Get, $"/api/chats/{chatId}/messages", "/api/chats/{chatId}/messages", 200);
        await Check(HttpMethod.Post, "/query", "/query", 200, """{"prompt":"Привет","useDocuments":false}""");
        await Check(HttpMethod.Get, "/api/users", "/api/users", 200);
        var userId = host.State.UserId.ToString();
        await Check(HttpMethod.Get, $"/api/users/{userId}/chats", "/api/users/{userId}/chats", 200);
        await Check(HttpMethod.Get, $"/api/users/{userId}/chats/{chatId}/messages", "/api/users/{userId}/chats/{chatId}/messages", 200);
        var createdUser = await Check(HttpMethod.Post, "/api/users", "/api/users", 201, """{"username":"reader","password":"test-password-123"}""");
        await Check(HttpMethod.Delete, "/api/users/" + createdUser!["id"]!.GetValue<string>(), "/api/users/{userId}", 204);
        await Check(HttpMethod.Delete, "/api/chats/" + chatId, "/api/chats/{chatId}", 204);
        await Check(HttpMethod.Post, "/api/auth/logout", "/api/auth/logout", 204);

        async Task<JsonNode?> Check(HttpMethod method, string url, string documentedPath, int status, string? body = null)
        {
            using var response = await host.SendAsync(method, url, body);
            Assert.Equal(status, (int)response.StatusCode);
            var json = await response.Content.ReadAsStringAsync();
            if (status == 204) { Assert.Empty(json); return null; }
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            var payload = JsonNode.Parse(json);
            AssertValid(BuildSchema(document, ResponseSchema(Operation(document, documentedPath, method.Method.ToLowerInvariant())["responses"]![status.ToString(CultureInfo.InvariantCulture)]!)), payload);
            return payload;
        }
    }

    [Theory]
    [InlineData("1024", true)]
    [InlineData("4096", true)]
    [InlineData("01024", true)]
    [InlineData("+1024", true)]
    [InlineData("+001024", true)]
    [InlineData("1", false)]
    [InlineData("1023", false)]
    [InlineData("4097", false)]
    [InlineData("-1024", false)]
    [InlineData("1024.0", false)]
    [InlineData("1e3", false)]
    [InlineData(" 1024", false)]
    [InlineData("1024 ", false)]
    public async Task Numeric_string_context_matches_actual_json_parsing_and_range(string value, bool valid)
    {
        await using var host = await TestHost.StartAsync(failGeneration: false);
        var document = await ReadDocument(host);
        await host.LoginAsync();
        var chat = await host.CreateChatAsync();
        var body = new JsonObject { ["prompt"] = "Привет", ["useDocuments"] = false, ["contextTokens"] = value };
        using var response = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", body.ToJsonString());
        Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(valid, IsValid(BuildSchema(document, document["components"]!["schemas"]!["SendChatMessageRequest"]!), body));
    }

    [Fact]
    public async Task Actual_errors_match_problem_schema_and_request_id()
    {
        await using var host = await TestHost.StartAsync();
        var document = await ReadDocument(host);
        await Check(HttpMethod.Get, "/api/chats", "/api/chats", 401);
        await host.LoginAsync();
        await Check(HttpMethod.Get, "/api/chats?limit=0", "/api/chats", 400);
        await Check(HttpMethod.Get, "/api/chats/" + Guid.NewGuid(), "/api/chats/{chatId}", 404);
        await Check(HttpMethod.Post, "/api/users", "/api/users", 409, """{"username":"admin","password":"test-password-123"}""");
        var chat = await host.CreateChatAsync();
        await Check(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", "/api/chats/{chatId}/messages", 503, """{"prompt":"Привет","useDocuments":false}""");

        async Task Check(HttpMethod method, string url, string documentedPath, int status, string? body = null)
        {
            using var response = await host.SendAsync(method, url, body);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            var schema = Operation(document, documentedPath, method.Method.ToLowerInvariant())["responses"]![status.ToString(CultureInfo.InvariantCulture)]!["content"]!["application/problem+json"]!["schema"]!;
            AssertValid(BuildSchema(document, schema), payload);
            Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), payload["requestId"]!.GetValue<string>());
            Assert.Null(payload["stackTrace"]);
            Assert.Null(payload["detail"]);
        }
    }

    private static async Task<JsonNode> ReadDocument(TestHost host)
    {
        using var response = await host.Client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    [Theory]
    [InlineData("/openapi/v2.json")]
    [InlineData("/openapi/V1.json")]
    [InlineData("/openapi/v1%0A.json")]
    [InlineData("/openapi/v1%20.json")]
    public async Task Unknown_document_version_uses_common_routing_error(string path)
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        using var response = await host.SendAsync(HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var error = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("not_found", error["code"]!.GetValue<string>());
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), error["requestId"]!.GetValue<string>());
    }

    private static JsonNode Operation(JsonNode document, string path, string method) => document["paths"]![path]![method]!;
    private static JsonNode Parameter(JsonNode operation, string name) => operation["parameters"]!.AsArray().Single(parameter => parameter!["name"]!.GetValue<string>().Equals(name, StringComparison.OrdinalIgnoreCase))!;
    private static string[] SecurityKeys(JsonNode operation) => operation["security"]![0]!.AsObject().Select(value => value.Key).Order().ToArray();
    private static JsonNode ResponseSchema(JsonNode response) => response["content"]!["application/json"]!["schema"]!;

}
