using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using doc_reader.Application.Contracts;
using doc_reader.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;
using static doc_reader.Tests.HttpContractSchema;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class HttpFixtureTests
{
    private const string Password = "fixture-only-password";
    private const string AdminId = "20000000-0000-0000-0000-000000000001";
    private const string UserId = "20000000-0000-0000-0000-000000000002";
    private const string ChatId = "10000000-0000-0000-0000-000000000001";
    private const string EmptyChatId = "10000000-0000-0000-0000-000000000002";
    private static readonly DateTime FixtureTime = new(2026, 10, 26, 8, 0, 0, DateTimeKind.Utc);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    [Fact]
    public async Task Current_http_fixtures_match_actual_pipeline_and_export_contract()
    {
        var scenarios = new JsonArray();
        var identifiers = new Dictionary<string, string>();
        await using var host = await CreateHost();
        var document = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;

        await Capture(host, "service.info", "anonymous", HttpMethod.Get, "/", "/");
        await Capture(host, "health.live", "anonymous", HttpMethod.Get, "/health/live", "/health/live");
        await Capture(host, "health.ready", "dependencies-healthy", HttpMethod.Get, "/health/ready", "/health/ready");
        await Capture(host, "auth.csrf", "anonymous", HttpMethod.Get, "/api/auth/csrf", "/api/auth/csrf");
        await Capture(host, "chats.unauthorized", "anonymous", HttpMethod.Get, "/api/chats", "/api/chats");
        await Capture(host, "geological-drafts.unauthorized", "anonymous", HttpMethod.Post, $"/api/agent-chats/{ChatId}/geological-drafts", "/api/agent-chats/{chatId}/geological-drafts", """{"goal":"report","documentIds":["40000000-0000-0000-0000-000000000001"]}""");
        await Capture(host, "agent-tools.unauthorized", "anonymous", HttpMethod.Post, $"/api/agent-chats/{ChatId}/tools/calculator", "/api/agent-chats/{chatId}/tools/{toolName}", """{"confirmed":true,"arguments":{"operation":"add","left":1,"right":2}}""");
        await Capture(host, "agent-profiles.unauthorized", "anonymous", HttpMethod.Post, "/api/admin/agents/profiles/geologist", "/api/admin/agents/profiles/{profile}", """{"model":{"model":"local"},"knowledgeSourceIds":[],"access":{"userIds":[],"groupIds":[]}}""");
        await Capture(host, "documents.admin.status.unauthorized", "anonymous", HttpMethod.Get, $"/api/admin/documents/{ChatId}/status", "/api/admin/documents/{documentId}/status");
        await Capture(host, "documents.admin.versions.unauthorized", "anonymous", HttpMethod.Get, $"/api/admin/documents/{ChatId}/versions", "/api/admin/documents/{documentId}/versions");
        await Capture(host, "documents.admin.retry.unauthorized", "anonymous", HttpMethod.Post, $"/api/admin/documents/{ChatId}/retry", "/api/admin/documents/{documentId}/retry");
        await Capture(host, "documents.version-download.unauthorized", "anonymous", HttpMethod.Get, $"/api/documents/{ChatId}/versions/{new string('a', 64)}/download", "/api/documents/{documentId}/versions/{contentHash}/download");
        await Capture(host, "documents.admin.source-delete.unauthorized", "anonymous", HttpMethod.Delete, $"/api/admin/documents/{ChatId}/source", "/api/admin/documents/{documentId}/source");
        await Capture(host, "documents.admin.clear-index.unauthorized", "anonymous", HttpMethod.Post, $"/api/admin/documents/{ChatId}/clear-index", "/api/admin/documents/{documentId}/clear-index");
        await Capture(host, "document-files.unauthorized", "anonymous", HttpMethod.Get, "/api/admin/document-files", "/api/admin/document-files");
        await Capture(host, "admin.role.unauthorized", "anonymous", HttpMethod.Put, "/api/admin/users/" + UserId + "/role", "/api/admin/users/{userId}/role", """{"roleId":"user"}""");
        await Capture(host, "admin.members.unauthorized", "anonymous", HttpMethod.Put, "/api/admin/groups/60000000-0000-0000-0000-000000000001/members", "/api/admin/groups/{groupId}/members", """{"userIds":[]}""");
        await Capture(host, "departments.list.unauthorized", "anonymous", HttpMethod.Get, "/api/admin/departments", "/api/admin/departments");
        await Capture(host, "departments.create.unauthorized", "anonymous", HttpMethod.Post, "/api/admin/departments", "/api/admin/departments", """{"name":"Department"}""");
        foreach (var (id, path) in new[]
        {
            ("user", "/api/admin/users/{userId}/departments"),
            ("agent", "/api/admin/agents/{agentId}/departments"),
            ("source", "/api/admin/knowledge-sources/{sourceId}/departments"),
            ("document", "/api/admin/documents/{documentId}/departments")
        })
        {
            var requestPath = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]+\}", UserId);
            await Capture(host, "departments." + id + ".get.unauthorized", "anonymous", HttpMethod.Get, requestPath, path);
            await Capture(host, "departments." + id + ".set.unauthorized", "anonymous", HttpMethod.Put, requestPath, path,
                id == "user" ? """{"departmentIds":[]}""" : """{"isSharedAcrossDepartments":false,"departmentIds":[]}""");
        }
        foreach (var (id, path) in new[]
        {
            ("agents", "/api/admin/agents/{agentId}/access"),
            ("sources", "/api/admin/knowledge-sources/{sourceId}/access"),
            ("documents", "/api/admin/documents/{documentId}/access"),
            ("audit", "/api/admin/audit-events/{eventId}/access")
        })
        {
            var requestPath = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]+\}", UserId);
            await Capture(host, "admin.acl." + id + ".unauthorized", "anonymous", HttpMethod.Put, requestPath, path, """{"access":{"userIds":[],"groupIds":[]}}""");
        }
        await Capture(host, "auth.csrf-rejected", "anonymous", HttpMethod.Post, "/api/auth/login", "/api/auth/login", LoginBody(), csrf: false);
        await Capture(host, "auth.invalid-credentials", "anonymous", HttpMethod.Post, "/api/auth/login", "/api/auth/login", """{"username":"missing-user","password":"fixture-wrong-password"}""");
        await Capture(host, "auth.login", "anonymous", HttpMethod.Post, "/api/auth/login", "/api/auth/login", LoginBody());
        await Capture(host, "auth.me", "admin", HttpMethod.Get, "/api/auth/me", "/api/auth/me");
        await Capture(host, "chats.page-first", "admin", HttpMethod.Get, "/api/chats?limit=1&offset=0", "/api/chats");
        await Capture(host, "chats.page-last", "admin", HttpMethod.Get, "/api/chats?limit=1&offset=1", "/api/chats");
        await Capture(host, "chats.page-empty", "admin", HttpMethod.Get, "/api/chats?limit=1&offset=2", "/api/chats");
        await Capture(host, "chats.invalid-limit", "admin", HttpMethod.Get, "/api/chats?limit=0", "/api/chats");
        await Capture(host, "chats.detail", "admin", HttpMethod.Get, "/api/chats/" + ChatId, "/api/chats/{chatId}");
        await Capture(host, "documents.empty", "admin", HttpMethod.Get, "/api/documents?limit=1", "/api/documents");
        await Capture(host, "documents.not-found", "admin", HttpMethod.Get, "/api/documents/40000000-0000-0000-0000-000000000001", "/api/documents/{documentId}");
        await Capture(host, "documents.download-not-found", "admin", HttpMethod.Get, "/api/documents/40000000-0000-0000-0000-000000000001/download", "/api/documents/{documentId}/download");
        await Capture(host, "agents.empty", "admin", HttpMethod.Get, "/api/agents?limit=1", "/api/agents");
        await Capture(host, "agents.not-found", "admin", HttpMethod.Get, "/api/agents/30000000-0000-0000-0000-000000000001", "/api/agents/{agentId}");
        await Capture(host, "admin-agents.empty", "admin", HttpMethod.Get, "/api/admin/agents?limit=1", "/api/admin/agents");
        await Capture(host, "admin-agents.not-found", "admin", HttpMethod.Get, "/api/admin/agents/30000000-0000-0000-0000-000000000001", "/api/admin/agents/{agentId}");
        await Capture(host, "admin-agents.versions-not-found", "admin", HttpMethod.Get, "/api/admin/agents/30000000-0000-0000-0000-000000000001/versions", "/api/admin/agents/{agentId}/versions");
        await Capture(host, "admin-agents.version-not-found", "admin", HttpMethod.Get, "/api/admin/agents/30000000-0000-0000-0000-000000000001/versions/30000000-0000-0000-0000-000000000002", "/api/admin/agents/{agentId}/versions/{versionId}");
        await Capture(host, "admin-agents.invalid-create", "admin", HttpMethod.Post, "/api/admin/agents", "/api/admin/agents", "{}");
        await Capture(host, "admin-agents.invalid-update", "admin", HttpMethod.Put, "/api/admin/agents/30000000-0000-0000-0000-000000000001", "/api/admin/agents/{agentId}", "{}");
        await Capture(host, "admin-agents.delete-not-found", "admin", HttpMethod.Delete, "/api/admin/agents/30000000-0000-0000-0000-000000000001", "/api/admin/agents/{agentId}");
        await Capture(host, "sources.empty", "admin", HttpMethod.Get, "/api/admin/knowledge-sources?limit=1", "/api/admin/knowledge-sources");
        await Capture(host, "documents.admin.empty", "admin", HttpMethod.Get, "/api/admin/documents?limit=1", "/api/admin/documents");
        await Capture(host, "documents.admin.invalid-register", "admin", HttpMethod.Post, "/api/admin/documents", "/api/admin/documents", "{}");
        await Capture(host, "documents.admin.invalid-enabled", "admin", HttpMethod.Put, "/api/admin/documents/40000000-0000-0000-0000-000000000001/enabled", "/api/admin/documents/{documentId}/enabled", "{}");
        await Capture(host, "documents.admin.invalid-sources", "admin", HttpMethod.Put, "/api/admin/documents/40000000-0000-0000-0000-000000000001/sources", "/api/admin/documents/{documentId}/sources", "{}");
        await Capture(host, "documents.admin.invalid-version-family", "admin", HttpMethod.Put, "/api/admin/documents/00000000-0000-0000-0000-000000000000/version-family", "/api/admin/documents/{documentId}/version-family", "{\"versionFamilyId\":null}");
        await Capture(host, "documents.admin.invalid-refresh", "admin", HttpMethod.Post, "/api/admin/documents/40000000-0000-0000-0000-000000000001/refresh?knowledgeSourceId=00000000-0000-0000-0000-000000000000", "/api/admin/documents/{documentId}/refresh");
        await Capture(host, "documents.admin.invalid-remove-index", "admin", HttpMethod.Delete, "/api/admin/documents/00000000-0000-0000-0000-000000000000/index", "/api/admin/documents/{documentId}/index");
        await Capture(host, "system.settings", "admin-default-overrides", HttpMethod.Get, "/api/admin/settings", "/api/admin/settings");
        await Capture(host, "system.settings.invalid", "admin", HttpMethod.Put, "/api/admin/settings", "/api/admin/settings", "{}");
        await Capture(host, "system.status", "admin-controlled-health", HttpMethod.Get, "/api/admin/status", "/api/admin/status");
        await Capture(host, "documents.admin.not-found", "admin", HttpMethod.Get, "/api/admin/documents/60000000-0000-0000-0000-000000000001", "/api/admin/documents/{documentId}");
        await Capture(host, "jobs.empty", "admin", HttpMethod.Get, "/api/jobs?limit=1", "/api/jobs");
        await Capture(host, "audit.empty", "admin", HttpMethod.Get, "/api/admin/audit-events?limit=1", "/api/admin/audit-events");
        await Capture(host, "groups.empty", "admin", HttpMethod.Get, "/api/admin/groups?limit=1", "/api/admin/groups");
        await Capture(host, "groups.not-found", "admin", HttpMethod.Get, "/api/admin/groups/60000000-0000-0000-0000-000000000001", "/api/admin/groups/{groupId}");
        await Capture(host, "groups.invalid-create", "admin", HttpMethod.Post, "/api/admin/groups", "/api/admin/groups", "{}");
        await Capture(host, "groups.invalid-update", "admin", HttpMethod.Put, "/api/admin/groups/60000000-0000-0000-0000-000000000001", "/api/admin/groups/{groupId}", "{}");
        await Capture(host, "groups.delete-not-found", "admin", HttpMethod.Delete, "/api/admin/groups/60000000-0000-0000-0000-000000000001", "/api/admin/groups/{groupId}");
        await Capture(host, "roles.empty", "admin", HttpMethod.Get, "/api/admin/roles?limit=1", "/api/admin/roles");
        await Capture(host, "audit.not-found", "admin", HttpMethod.Get, "/api/admin/audit-events/80000000-0000-0000-0000-000000000001", "/api/admin/audit-events/{eventId}");
        await Capture(host, "jobs.not-found", "admin", HttpMethod.Get, "/api/jobs/90000000-0000-0000-0000-000000000001", "/api/jobs/{jobId}");
        await Capture(host, "jobs.invalid-create", "admin", HttpMethod.Post, "/api/admin/jobs", "/api/admin/jobs", "{}");
        await Capture(host, "jobs.retry-not-found", "admin", HttpMethod.Post, "/api/admin/jobs/retry", "/api/admin/jobs/retry", """{"jobId":"90000000-0000-0000-0000-000000000001"}""");
        await Capture(host, "sources.not-found", "admin", HttpMethod.Get, "/api/admin/knowledge-sources/70000000-0000-0000-0000-000000000001", "/api/admin/knowledge-sources/{sourceId}");
        await Capture(host, "sources.invalid-create", "admin", HttpMethod.Post, "/api/admin/knowledge-sources", "/api/admin/knowledge-sources", "{}");
        await Capture(host, "sources.invalid-update", "admin", HttpMethod.Put, "/api/admin/knowledge-sources/70000000-0000-0000-0000-000000000001", "/api/admin/knowledge-sources/{sourceId}", "{}");
        await Capture(host, "sources.delete-not-found", "admin", HttpMethod.Delete, "/api/admin/knowledge-sources/70000000-0000-0000-0000-000000000001", "/api/admin/knowledge-sources/{sourceId}");
        await Capture(host, "agent-chats.agent-not-found", "admin", HttpMethod.Post, "/api/agent-chats", "/api/agent-chats", """{"agentId":"30000000-0000-0000-0000-000000000001","title":"Test"}""");
        await Capture(host, "agent-chats.empty", "admin", HttpMethod.Get, "/api/agent-chats?limit=1", "/api/agent-chats");
        await Capture(host, "agent-chats.not-found", "admin", HttpMethod.Get, "/api/agent-chats/" + ChatId, "/api/agent-chats/{chatId}");
        await Capture(host, "agent-chats.messages-not-found", "admin", HttpMethod.Get, $"/api/agent-chats/{ChatId}/messages", "/api/agent-chats/{chatId}/messages");
        await Capture(host, "agent-chats.send-not-found", "admin", HttpMethod.Post, $"/api/agent-chats/{ChatId}/messages", "/api/agent-chats/{chatId}/messages", """{"prompt":"test","useDocuments":false}""");
        await Capture(host, "agent-chats.export-not-found", "admin", HttpMethod.Get, $"/api/agent-chats/{ChatId}/export", "/api/agent-chats/{chatId}/export");
        await Capture(host, "agent-chats.rename-not-found", "admin", HttpMethod.Patch, "/api/agent-chats/" + ChatId, "/api/agent-chats/{chatId}", """{"title":"New title"}""");
        await Capture(host, "agent-chats.delete-not-found", "admin", HttpMethod.Delete, "/api/agent-chats/" + ChatId, "/api/agent-chats/{chatId}");
        await Capture(host, "chats.not-found", "admin", HttpMethod.Get, "/api/chats/10000000-0000-0000-0000-000000000099", "/api/chats/{chatId}");
        await Capture(host, "chats.invalid-uuid", "admin", HttpMethod.Get, "/api/chats/not-a-uuid", "/api/chats/{chatId}");
        await Capture(host, "messages.page-latest", "admin", HttpMethod.Get, $"/api/chats/{ChatId}/messages?limit=2", "/api/chats/{chatId}/messages");
        await Capture(host, "messages.page-earlier", "admin", HttpMethod.Get, $"/api/chats/{ChatId}/messages?limit=2&beforeMessageId=9007199254740995", "/api/chats/{chatId}/messages");
        await Capture(host, "messages.page-empty", "admin", HttpMethod.Get, $"/api/chats/{ChatId}/messages?limit=2&beforeMessageId=1", "/api/chats/{chatId}/messages");
        await Capture(host, "messages.invalid-cursor", "admin", HttpMethod.Get, $"/api/chats/{ChatId}/messages?beforeMessageId=01", "/api/chats/{chatId}/messages");
        await Capture(host, "users.page-first", "admin", HttpMethod.Get, "/api/users?limit=1", "/api/users");
        await Capture(host, "users.chats", "admin", HttpMethod.Get, $"/api/users/{AdminId}/chats?limit=1", "/api/users/{userId}/chats");
        await Capture(host, "users.messages", "admin", HttpMethod.Get, $"/api/users/{AdminId}/chats/{ChatId}/messages?limit=2", "/api/users/{userId}/chats/{chatId}/messages");
        await Capture(host, "users.own-deletion-forbidden", "admin", HttpMethod.Delete, "/api/users/" + AdminId, "/api/users/{userId}");
        await Capture(host, "users.username-conflict", "admin", HttpMethod.Post, "/api/users", "/api/users", LoginBody());
        var createdUser = await Capture(host, "users.create", "admin", HttpMethod.Post, "/api/users", "/api/users", """{"username":"fixture-new-user","password":"fixture-only-password","role":"user"}""", assignedId: "20000000-0000-0000-0000-000000000003");
        await Capture(host, "users.delete", "admin", HttpMethod.Delete, "/api/users/" + createdUser!["id"]!.GetValue<string>(), "/api/users/{userId}");
        var createdChat = await Capture(host, "chats.create", "admin", HttpMethod.Post, "/api/chats", "/api/chats", """{"title":"Диалог из HTTP-фикстуры"}""", assignedId: "10000000-0000-0000-0000-000000000003");
        var newChatId = createdChat!["id"]!.GetValue<string>();
        await Capture(host, "messages.completed", "admin", HttpMethod.Post, $"/api/chats/{newChatId}/messages", "/api/chats/{chatId}/messages", """{"prompt":"Привет","useDocuments":false,"contextTokens":1024}""");
        await Capture(host, "messages.invalid-context", "admin", HttpMethod.Post, $"/api/chats/{newChatId}/messages", "/api/chats/{chatId}/messages", """{"prompt":"Привет","useDocuments":false,"contextTokens":1023}""");
        await Capture(host, "query.completed", "admin", HttpMethod.Post, "/query", "/query", """{"prompt":"Привет","useDocuments":false}""");
        await Capture(host, "query.no-documents", "empty-document-library", HttpMethod.Post, "/query", "/query", """{"prompt":"Привет","useDocuments":true}""");
        await Capture(host, "query.invalid-json", "admin", HttpMethod.Post, "/query", "/query", "{\"prompt\":", rawBody: true);
        await Capture(host, "query.unsupported-media-type", "admin", HttpMethod.Post, "/query", "/query", "{}", contentType: "text/plain");
        await Capture(host, "routing.not-found", "admin", HttpMethod.Get, "/api/fixture-missing-route", null);
        await Capture(host, "routing.method-not-allowed", "admin", HttpMethod.Put, "/api/chats/" + ChatId, null);
        await Capture(host, "chats.rename", "admin-owner", HttpMethod.Patch, "/api/chats/" + newChatId, "/api/chats/{chatId}", """{"title":"Переименованный диалог"}""");
        host.State.ListUsersError = new InvalidOperationException("SYNTHETIC_SECRET");
        await Capture(host, "users.internal-error", "store-failure", HttpMethod.Get, "/api/users", "/api/users");
        host.State.ListUsersError = null;
        await Capture(host, "chats.delete", "admin", HttpMethod.Delete, "/api/chats/" + newChatId, "/api/chats/{chatId}");
        await Capture(host, "auth.logout", "admin", HttpMethod.Post, "/api/auth/logout", "/api/auth/logout");
        await Capture(host, "auth.session-ended", "anonymous-after-logout", HttpMethod.Get, "/api/auth/me", "/api/auth/me");

        await using (var regular = await CreateHost(role: "user"))
        {
            await Login(regular, "user");
            await Capture(regular, "users.forbidden", "user", HttpMethod.Get, "/api/users", "/api/users");
            await Capture(regular, "chats.other-owner", "user", HttpMethod.Get, "/api/chats/" + ChatId, "/api/chats/{chatId}");
        }
        await using (var failed = await CreateHost(failGeneration: true, ready: false))
        {
            await Capture(failed, "health.dependencies-unavailable", "dependencies-unavailable", HttpMethod.Get, "/health/ready", "/health/ready");
            await Login(failed);
            await Capture(failed, "messages.generation-failed", "generation-unavailable", HttpMethod.Post, $"/api/chats/{EmptyChatId}/messages", "/api/chats/{chatId}/messages", """{"prompt":"Привет","useDocuments":false}""");
            await Capture(failed, "messages.failed-history", "generation-unavailable", HttpMethod.Get, $"/api/chats/{EmptyChatId}/messages", "/api/chats/{chatId}/messages");
            await Capture(failed, "query.generation-failed", "generation-unavailable", HttpMethod.Post, "/query", "/query", """{"prompt":"Привет","useDocuments":false}""");
        }
        await using (var denied = await CreateHost(unscopedDocuments: true))
        {
            await Login(denied);
            await Capture(denied, "query.document-access-denied", "admin-without-document-assignment", HttpMethod.Post, "/query", "/query", """{"prompt":"Привет","useDocuments":true}""");
            await Capture(denied, "messages.document-access-denied", "admin-without-document-assignment", HttpMethod.Post, $"/api/chats/{EmptyChatId}/messages", "/api/chats/{chatId}/messages", """{"prompt":"Привет","useDocuments":true}""");
            await Capture(denied, "users.other-history-hidden", "admin-without-history-assignment", HttpMethod.Get, $"/api/users/{UserId}/chats", "/api/users/{userId}/chats");
            await Capture(denied, "users.other-messages-hidden", "admin-without-history-assignment", HttpMethod.Get, $"/api/users/{UserId}/chats/{ChatId}/messages", "/api/users/{userId}/chats/{chatId}/messages");
        }
        await using (var limited = await CreateHost())
        {
            const string invalidLogin = """{"username":"missing-user","password":"fixture-wrong-password"}""";
            for (var attempt = 0; attempt < 20; attempt++)
            {
                using var rejected = await limited.SendAsync(HttpMethod.Post, "/api/auth/login", invalidLogin);
                Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            }
            await Capture(limited, "auth.rate-limited", "login-rate-exhausted", HttpMethod.Post, "/api/auth/login", "/api/auth/login", invalidLogin);
        }

        var recording = new JsonObject { ["schemaVersion"] = 1, ["apiVersion"] = "v1", ["availability"] = "implemented", ["scenarios"] = scenarios };
        var text = recording.ToJsonString(Json) + Environment.NewLine;
        Assert.DoesNotContain("SYNTHETIC_SECRET", text);
        Assert.DoesNotContain("CfDJ", text); // No real DataProtection token/cookie may reach the fixture or artifact.
        foreach (var scenario in scenarios) ValidateScenario(document, scenario!);
        var publishedIds = document["paths"]!.AsObject().SelectMany(path => path.Value!.AsObject().Select(operation => operation.Value!["operationId"]!.GetValue<string>())).Order();
        Assert.Equal(publishedIds, scenarios.Select(item => item!["operationId"]?.GetValue<string>()).OfType<string>().Distinct().Order());
        foreach (var status in new[] { 200, 201, 204, 400, 401, 403, 404, 405, 409, 415, 429, 500, 503 })
            Assert.Contains(scenarios, scenario => scenario!["response"]!["status"]!.GetValue<int>() == status);
        var expectedPath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", "current-api.json");
        if (Environment.GetEnvironmentVariable("GEO_AI_UPDATE_HTTP_FIXTURES") == "1")
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "doc-reader.slnx"))) directory = directory.Parent;
            Assert.NotNull(directory);
            expectedPath = Path.Combine(directory.FullName, "doc-reader.Tests", "Fixtures", "HTTP", "current-api.json");
            await File.WriteAllTextAsync(expectedPath, text);
        }
        Assert.True(File.Exists(expectedPath), "Record the HTTP fixture once using the documented GEO_AI_UPDATE_HTTP_FIXTURES command.");
        var expected = JsonNode.Parse(await File.ReadAllTextAsync(expectedPath))!;
        Assert.Equal(expected["scenarios"]!.AsArray().Select(item => item!["id"]!.GetValue<string>()), scenarios.Select(item => item!["id"]!.GetValue<string>()));
        foreach (var scenario in scenarios)
        {
            var stored = expected["scenarios"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == scenario!["id"]!.GetValue<string>());
            Assert.True(JsonNode.DeepEquals(stored, scenario), $"HTTP fixture {scenario!["id"]} drifted. Review the HTTP change before regenerating fixtures.");
        }
        Assert.True(JsonNode.DeepEquals(expected, recording), "HTTP fixture envelope metadata drifted.");
        await Export(host, document, expected);

        async Task<JsonNode?> Capture(TestHost current, string id, string precondition, HttpMethod method, string path, string? route,
            string? body = null, bool csrf = true, bool rawBody = false, string contentType = "application/json", string? assignedId = null)
        {
            current.RequestId = "fixture-" + id.Replace('.', '-');
            using var response = await current.SendAsync(method, path, body, csrf, contentType);
            var responseText = await response.Content.ReadAsStringAsync();
            var payload = responseText.Length == 0 ? null : JsonNode.Parse(responseText);
            if (assignedId is not null)
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                identifiers.Add(payload!["id"]!.GetValue<string>(), assignedId);
            }
            var request = new JsonObject { ["method"] = method.Method, ["path"] = ReplaceIdentifiers(path, identifiers), ["headers"] = RequestHeaders(response.RequestMessage!) };
            if (body is not null) request[rawBody ? "bodyText" : "body"] = rawBody ? JsonValue.Create(body) : JsonNode.Parse(body);
            var scenario = new JsonObject
            {
                ["id"] = id,
                ["precondition"] = precondition,
                ["routeTemplate"] = route,
                ["operationId"] = route is null ? null : document["paths"]![route]![method.Method.ToLowerInvariant()]!["operationId"]!.GetValue<string>(),
                ["request"] = request,
                ["response"] = new JsonObject { ["status"] = (int)response.StatusCode, ["headers"] = ResponseHeaders(response, identifiers), ["body"] = NormalizeBody(payload, identifiers) }
            };
            scenarios.Add(scenario);
            return payload;
        }
    }

    private static async Task<TestHost> CreateHost(bool failGeneration = false, bool ready = true, string role = "admin", bool unscopedDocuments = false)
    {
        var host = await TestHost.StartAsync(failGeneration: failGeneration, healthChecks: new FixtureHealthChecks(ready),
            configureServices: unscopedDocuments ? services => services.AddSingleton<IDocumentLibrary, doc_reader.Infrastructure.Documents.FileDocumentLibrary>() : null);
        var current = new AppUser { Id = Guid.Parse(role == "admin" ? AdminId : UserId), Username = role == "admin" ? "fixture-admin" : "fixture-user", Role = role, CreatedAtUtc = FixtureTime };
        current.NormalizedUsername = current.Username.ToUpperInvariant();
        using (var scope = host.Services.CreateScope()) current.PasswordHash = scope.ServiceProvider.GetRequiredService<IUserPasswordHasher>().Hash(current, Password);
        host.State.Users.Add(current);
        if (role == "admin") host.State.Users.Add(new AppUser { Id = Guid.Parse(UserId), Username = "fixture-user", NormalizedUsername = "FIXTURE-USER", Role = "user", CreatedAtUtc = FixtureTime });
        host.State.Chats.Add(new Chat { Id = Guid.Parse(ChatId), UserId = Guid.Parse(AdminId), Title = "История со строковыми ID", CreatedAtUtc = FixtureTime, UpdatedAtUtc = FixtureTime });
        host.State.Chats.Add(new Chat { Id = Guid.Parse(EmptyChatId), UserId = Guid.Parse(AdminId), Title = "Пустой диалог", CreatedAtUtc = FixtureTime, UpdatedAtUtc = FixtureTime.AddMinutes(-1) });
        var states = new[] { ChatMessageStatus.Completed, ChatMessageStatus.Completed, ChatMessageStatus.Pending, ChatMessageStatus.Failed };
        var ids = new[] { 9007199254740993L, 9007199254740994L, 9007199254740995L, long.MaxValue };
        for (var index = 0; index < ids.Length; index++) host.State.Messages.Add(new ChatMessage
        {
            Id = ids[index],
            ChatId = Guid.Parse(ChatId),
            CreatedAtUtc = FixtureTime,
            Role = index == 0 ? ChatMessageRole.User : ChatMessageRole.Assistant,
            Content = index < 2 ? "Синтетическое сообщение." : "",
            Status = states[index],
            Error = states[index] == ChatMessageStatus.Failed ? "Синтетическая ошибка генерации." : null
        });
        return host;
    }

    private static string LoginBody(string role = "admin") => JsonSerializer.Serialize(new { username = role == "admin" ? "fixture-admin" : "fixture-user", password = Password });
    private static async Task Login(TestHost host, string role = "admin")
    {
        using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", LoginBody(role));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static JsonObject RequestHeaders(HttpRequestMessage request)
    {
        var headers = new JsonObject();
        foreach (var name in new[] { "X-Request-ID", "X-CSRF-TOKEN", "Cookie" })
            if (request.Headers.TryGetValues(name, out var values)) headers[name] = name switch
            {
                "X-CSRF-TOKEN" => "fixture-csrf-token",
                "Cookie" => string.Join("; ", string.Join("; ", values).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(value => CookiePair(value)).Order()),
                _ => values.Single()
            };
        if (request.Content?.Headers.ContentType is not null) headers["Content-Type"] = request.Content.Headers.ContentType.ToString();
        return headers;
    }

    private static JsonObject ResponseHeaders(HttpResponseMessage response, Dictionary<string, string> identifiers)
    {
        var headers = new JsonObject();
        if (response.Content.Headers.ContentType is not null) headers["Content-Type"] = response.Content.Headers.ContentType.ToString();
        foreach (var name in new[] { "X-Request-ID", "Cache-Control", "X-Page-Limit", "X-Has-More", "X-Next-Offset", "X-Next-Cursor", "Location", "Allow" })
            if (response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)) headers[name] = ReplaceIdentifiers(string.Join(", ", values), identifiers);
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies)) headers["Set-Cookie"] = new JsonArray(cookies.Select(cookie =>
        {
            var parts = cookie.Split(';', StringSplitOptions.TrimEntries);
            parts[0] = CookiePair(parts[0]);
            for (var index = 1; index < parts.Length; index++)
                if (parts[index].StartsWith("expires=", StringComparison.OrdinalIgnoreCase) && !parts[index].Contains("1970", StringComparison.Ordinal)) parts[index] = "expires=Mon, 26 Oct 2026 16:00:00 GMT";
            return (JsonNode)JsonValue.Create(string.Join("; ", parts))!;
        }).ToArray());
        return headers;
    }

    private static string CookiePair(string pair)
    {
        var separator = pair.IndexOf('=');
        var name = pair[..separator];
        Assert.Contains(name, new[] { "doc-reader.csrf", "doc-reader.session" });
        return name + "=" + (pair[(separator + 1)..].Length == 0 ? "" : name == "doc-reader.csrf" ? "fixture-csrf-cookie" : "fixture-session-cookie");
    }

    private static JsonNode? NormalizeBody(JsonNode? body, Dictionary<string, string> identifiers, string? property = null)
    {
        if (body is JsonObject obj) return new JsonObject(obj.Select(item => new KeyValuePair<string, JsonNode?>(item.Key, NormalizeBody(item.Value, identifiers, item.Key))));
        if (body is JsonArray array) return new JsonArray(array.Select(item => NormalizeBody(item, identifiers)).ToArray());
        if (body is JsonValue value && value.TryGetValue<string>(out var text))
            return JsonValue.Create(property == "token" ? "fixture-csrf-token" : property?.EndsWith("AtUtc", StringComparison.Ordinal) == true ? "2026-10-26T08:00:00Z" : ReplaceIdentifiers(text, identifiers));
        return body?.DeepClone();
    }

    private static string ReplaceIdentifiers(string value, Dictionary<string, string> identifiers)
    {
        foreach (var pair in identifiers) value = value.Replace(pair.Key, pair.Value, StringComparison.OrdinalIgnoreCase);
        return value;
    }

    private static void ValidateScenario(JsonNode document, JsonNode scenario)
    {
        var response = scenario["response"]!;
        var status = response["status"]!.GetValue<int>();
        var headers = response["headers"]!;
        Assert.Equal(scenario["request"]!["headers"]!["X-Request-ID"]!.GetValue<string>(), headers["X-Request-ID"]!.GetValue<string>());
        if (status == 204) { Assert.Null(response["body"]); Assert.Null(headers["Content-Type"]); return; }
        JsonNode schema;
        if (scenario["routeTemplate"] is JsonValue route)
        {
            var operation = document["paths"]![route.GetValue<string>()]![scenario["request"]!["method"]!.GetValue<string>().ToLowerInvariant()]!;
            Assert.Equal(scenario["operationId"]!.GetValue<string>(), operation["operationId"]!.GetValue<string>());
            var mediaType = headers["Content-Type"]!.GetValue<string>().Split(';')[0];
            var responseDefinition = operation["responses"]![status.ToString(CultureInfo.InvariantCulture)]!;
            schema = responseDefinition["content"]![mediaType]!["schema"]!;
            foreach (var header in responseDefinition["headers"]!.AsObject())
            {
                if (headers[header.Key] is not JsonNode actual) continue; // Next-page headers are conditional.
                var headerSchema = header.Value!["schema"]!;
                var values = actual is JsonArray multiple ? multiple.Select(value => value!.GetValue<string>()) : [actual.GetValue<string>()];
                foreach (var value in values)
                {
                    JsonNode typed = headerSchema["type"]!.GetValue<string>() switch
                    {
                        "integer" => JsonValue.Create(int.Parse(value, CultureInfo.InvariantCulture))!,
                        "boolean" => JsonValue.Create(bool.Parse(value))!,
                        _ => JsonValue.Create(value)!
                    };
                    AssertValid(BuildSchema(document, headerSchema), typed);
                }
            }
            if (status < 400 && scenario["request"]!["body"] is JsonNode requestBody)
                AssertValid(BuildSchema(document, operation["requestBody"]!["content"]!["application/json"]!["schema"]!), requestBody);
        }
        else { Assert.Contains(status, new[] { 404, 405 }); schema = document["components"]!["schemas"]!["ApiErrorResponse"]!; }
        AssertValid(BuildSchema(document, schema), response["body"]);
        if (status >= 400)
        {
            Assert.Equal("application/problem+json", headers["Content-Type"]!.GetValue<string>().Split(';')[0]);
            Assert.Equal(status, response["body"]!["status"]!.GetValue<int>());
            Assert.Equal(headers["X-Request-ID"]!.GetValue<string>(), response["body"]!["requestId"]!.GetValue<string>());
            foreach (var forbidden in new[] { "detail", "exception", "stackTrace", "traceId" }) Assert.Null(response["body"]![forbidden]);
        }
    }

    private static async Task Export(TestHost host, JsonNode document, JsonNode fixtures)
    {
        var destination = Path.Combine(AppContext.BaseDirectory, "HttpContract");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "openapi.v1.json"), document.ToJsonString(Json));
        File.WriteAllText(Path.Combine(destination, "http-fixtures.json"), fixtures.ToJsonString(Json));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "DTO", "planned-api.json"), Path.Combine(destination, "planned-dto.json"), overwrite: true);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", "manifest.json"), Path.Combine(destination, "manifest.json"), overwrite: true);
        File.WriteAllText(Path.Combine(destination, "README.md"), File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", "README.md"))
            .Replace("../../../doc-reader/OpenApi/PlannedApi.md", "PlannedApi.md", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(destination, "PlannedApi.md"), File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", "PlannedApi.md"))
            .Replace("../../doc-reader.Tests/Fixtures/HTTP/README.md", "README.md", StringComparison.Ordinal));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", "planned-openapi.v1.json"), Path.Combine(destination, "planned-openapi.v1.json"), overwrite: true);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", "planned-api.json"), Path.Combine(destination, "planned-http-fixtures.json"), overwrite: true);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", "management-api.json"), Path.Combine(destination, "management-http-fixtures.json"), overwrite: true);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "HTTP", "Api.md"), Path.Combine(destination, "Api.md"), overwrite: true);
        await File.WriteAllTextAsync(Path.Combine(destination, "fixtures-openapi.v1.json"), await host.Client.GetStringAsync("/openapi/fixtures.json"));
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(destination, "manifest.json")))!;
        Assert.Equal(fixtures["apiVersion"]!.GetValue<string>(), manifest["apiVersion"]!.GetValue<string>());
        Assert.Equal("planned", manifest["files"]!["planned-openapi.v1.json"]!["availability"]!.GetValue<string>());
        Assert.Equal("not-implemented", manifest["files"]!["planned-openapi.v1.json"]!["implementationStatus"]!.GetValue<string>());
        Assert.True(manifest["files"]!["planned-openapi.v1.json"]!["httpRoutesDefined"]!.GetValue<bool>());
        foreach (var file in manifest["files"]!.AsObject()) Assert.True(File.Exists(Path.Combine(destination, file.Key)), file.Key);
    }

    private sealed class FixtureHealthChecks(bool ready) : HealthCheckService
    {
        public override Task<HealthReport> CheckHealthAsync(Func<HealthCheckRegistration, bool>? predicate, CancellationToken cancellationToken = default)
        {
            var entries = new Dictionary<string, HealthReportEntry>();
            foreach (var name in new[] { "self", "postgres", "ollama", "qdrant" })
            {
                var registration = new HealthCheckRegistration(name, _ => throw new NotSupportedException(), null, [name == "self" ? "live" : "ready"]);
                if (predicate is not null && !predicate(registration)) continue;
                var status = ready || name is "self" or "postgres" ? HealthStatus.Healthy : HealthStatus.Unhealthy;
                entries.Add(name, new HealthReportEntry(status, "SYNTHETIC_SECRET", TimeSpan.Zero, null, null));
            }
            return Task.FromResult(new HealthReport(entries, TimeSpan.Zero));
        }
    }
}
