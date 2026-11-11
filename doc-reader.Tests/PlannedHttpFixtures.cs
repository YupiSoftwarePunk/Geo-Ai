using System.Text.Json.Nodes;
using doc_reader.Api.OpenApi;

namespace doc_reader.Tests;

// Synthetic examples of the planned contract, not recordings from implemented endpoints.
internal static class PlannedHttpFixtures
{
    internal const string AgentId = "30000000-0000-0000-0000-000000000001";
    internal const string ChatId = "10000000-0000-0000-0000-000000000004";
    private const string DocumentId = "40000000-0000-0000-0000-000000000001";
    private const string JobId = "50000000-0000-0000-0000-000000000001";
    private const string UserId = "20000000-0000-0000-0000-000000000001";
    private const string Date = "2026-10-26T08:00:00Z";

    internal static JsonNode Create(JsonNode document)
    {
        var payloads = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "DTO", "planned-api.json")))!;
        var existing = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "DTO", "current-api.json")))!;
        var scenarios = new JsonArray();
        foreach (var item in PlannedApiContract.Operations)
        {
            var request = Request(item, payloads);
            var response = Response(item, payloads, existing);
            Add(item, "success", item.Success, request, response);
            if (item.Page is not null)
            {
                Add(item, "empty", 200, request, new JsonArray(), page: "empty");
                Add(item, "last-page", 200, request, SecondPage(response!, item), page: "last-page");
            }
            foreach (var failure in document["paths"]![item.Path]![item.Method.ToLowerInvariant()]!["responses"]!.AsObject())
            {
                var status = int.Parse(failure.Key, System.Globalization.CultureInfo.InvariantCulture);
                if (status < 400) continue;
                var code = failure.Value!["description"]!.GetValue<string>().Split(" / ")[0];
                Add(item, code, status, InvalidRequest(request, status), Error(status, code));
            }
        }
        var job = payloads["job"]!;
        foreach (var status in new[] { "queued", "processing", "succeeded", "succeeded_with_warnings", "failed" })
        {
            var state = job.DeepClone();
            state["status"] = status;
            state["startedAtUtc"] = status == "queued" ? null : Date;
            state["finishedAtUtc"] = status is "queued" or "processing" ? null : Date;
            if (status == "failed") state["failure"] = Issue("fixture_indexing_failed");
            if (status == "succeeded_with_warnings") state["warnings"] = new JsonArray(Issue("fixture_indexing_warning"));
            Add(PlannedApiContract.Operations.Single(item => item.Id == "Jobs_Get"), status, 200, null, state);
        }
        var retried = job.DeepClone();
        retried["id"] = "50000000-0000-0000-0000-000000000002";
        retried["attempt"] = 2;
        Add(PlannedApiContract.Operations.Single(item => item.Id == "Jobs_Get"), "retry-queued", 200, null, retried, resourceJobId: retried["id"]!.GetValue<string>());
        var messageOperation = PlannedApiContract.Operations.Single(item => item.Id == "AgentMessages_List");
        foreach (var status in new[] { "pending", "failed" })
        {
            var message = Message(existing);
            message["status"] = status;
            message["content"] = "";
            message["error"] = status == "failed" ? "Синтетический отказ модели." : null;
            Add(messageOperation, status, 200, null, new JsonArray(message), page: "empty");
        }
        var setRole = PlannedApiContract.Operations.Single(item => item.Id == "AdminUsers_SetRole");
        foreach (var role in doc_reader.Domain.Authorization.SystemRoles.All)
        {
            var result = existing["user"]!.DeepClone();
            result["role"] = role;
            Add(setRole, "role-" + role, 200, new JsonObject { ["roleId"] = role }, result);
        }
        Add(setRole, "role_not_found", 404, new JsonObject { ["roleId"] = "fixture-unknown-role" }, Error(404, "role_not_found"));
        var noDocuments = Error(400, "no_readable_documents");
        noDocuments["supportedExtensions"] = new JsonArray(".txt");
        Add(PlannedApiContract.Operations.Single(item => item.Id == "AgentMessages_Send"), "no_readable_documents", 400,
            new JsonObject { ["prompt"] = "Привет", ["useDocuments"] = true }, noDocuments);
        return new JsonObject { ["schemaVersion"] = 1, ["apiVersion"] = "v1", ["availability"] = "planned", ["scenarios"] = scenarios };

        void Add(PlannedApiContract.Operation item, string variant, int status, JsonNode? body, JsonNode? result, string? page = null, string? resourceJobId = null)
        {
            var id = item.Id + "." + variant;
            var requestId = "planned-" + (scenarios.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var path = item.Path.Replace("{agentId}", AgentId).Replace("{chatId}", ChatId).Replace("{documentId}", DocumentId).Replace("{jobId}", resourceJobId ?? JobId).Replace("{userId}", UserId);
            if (item.Page is not null) path += item.Page == "cursor"
                ? page == "last-page" ? "?limit=1&beforeMessageId=9007199254740993" : "?limit=1"
                : page == "last-page" ? "?limit=1&offset=1" : "?limit=1&offset=0";
            if (status == 400 && result!["code"]!.GetValue<string>() == "validation_failed" && item.Request is null)
            {
                if (item.Page is not null) path = path.Replace("limit=1", "limit=0", StringComparison.Ordinal);
                else path = path.Replace(AgentId, "not-a-uuid").Replace(ChatId, "not-a-uuid").Replace(DocumentId, "not-a-uuid").Replace(resourceJobId ?? JobId, "not-a-uuid");
            }
            var headers = new JsonObject { ["X-Request-ID"] = requestId };
            if (status != 401) headers["Cookie"] = item.Method == "GET" ? "doc-reader.session=fixture-session-cookie" : "doc-reader.csrf=fixture-csrf-cookie; doc-reader.session=fixture-session-cookie";
            if (item.Method != "GET" && status != 401) headers["X-CSRF-TOKEN"] = "fixture-csrf-token";
            var requestNode = new JsonObject { ["method"] = item.Method, ["path"] = path, ["headers"] = headers };
            if (body is not null)
            {
                requestNode["body"] = body.DeepClone();
                headers["Content-Type"] = status == 415 ? "text/plain" : "application/json";
            }
            var responseHeaders = new JsonObject { ["X-Request-ID"] = requestId, ["Cache-Control"] = "no-store" };
            if (status != 204) responseHeaders["Content-Type"] = status >= 400 ? "application/problem+json" : "application/json";
            if (status == item.Success && item.Location is not null)
            {
                var location = item.Location.Replace("{agentId}", AgentId).Replace("{chatId}", ChatId).Replace("{documentId}", DocumentId);
                if (location.Contains("{jobId}", StringComparison.Ordinal)) location = location.Replace("{jobId}", result!["id"]!.GetValue<string>());
                responseHeaders["Location"] = location;
            }
            if (status == 200 && item.Page is not null)
            {
                responseHeaders["X-Page-Limit"] = "1";
                responseHeaders["X-Has-More"] = page is null ? "true" : "false";
                if (page is null) responseHeaders[item.Page == "cursor" ? "X-Next-Cursor" : "X-Next-Offset"] = item.Page == "cursor" ? "9007199254740993" : "1";
            }
            var responseBody = result?.DeepClone();
            if (status >= 400) responseBody!["requestId"] = requestId;
            if (status == 400 && responseBody!["code"]!.GetValue<string>() == "validation_failed")
            {
                var field = Request(item, payloads)?.AsObject().First().Key ?? (item.Page is not null ? "limit" : item.Path.Split('/').First(part => part.StartsWith('{')).Trim('{', '}'));
                responseBody["errors"] = new JsonObject { [field] = new JsonArray("Недопустимое значение поля.") };
            }
            scenarios.Add(new JsonObject
            {
                ["id"] = id,
                ["availability"] = "planned",
                ["operationId"] = item.Id,
                ["routeTemplate"] = item.Path,
                ["precondition"] = status == 401 ? "anonymous" : status == 403 ? "account-without-required-permission" : "required-role-and-explicit-resource-assignment",
                ["request"] = requestNode,
                ["response"] = new JsonObject { ["status"] = status, ["headers"] = responseHeaders, ["body"] = responseBody }
            });
        }
    }

    private static JsonNode? Request(PlannedApiContract.Operation item, JsonNode data) => item.Id switch
    {
        "AdminAgents_Create" or "AdminAgents_Update" => Select(data["agentConfiguration"]!, "name", "description", "status", "systemInstructions", "model", "knowledgeSourceIds", "allowedTools", "access", "responseFormat"),
        "AgentChats_Create" => new JsonObject { ["agentId"] = AgentId, ["title"] = "Диалог с агентом" },
        "AgentChats_Rename" => new JsonObject { ["title"] = "Новое название" },
        "AgentMessages_Send" => new JsonObject { ["prompt"] = "Привет", ["useDocuments"] = false },
        "AdminDocuments_Register" => new JsonObject { ["sourceFileId"] = "fixture-source-file", ["knowledgeSourceIds"] = new JsonArray(), ["access"] = data["agentConfiguration"]!["access"]!.DeepClone(), ["versionFamilyId"] = null },
        "AdminDocuments_SetEnabled" => new JsonObject { ["isEnabled"] = false },
        "AdminDocuments_SetAccess" => new JsonObject { ["access"] = data["agentConfiguration"]!["access"]!.DeepClone() },
        "AdminJobs_Retry" => new JsonObject { ["jobId"] = JobId },
        "AdminUsers_SetRole" => new JsonObject { ["roleId"] = "user" },
        _ => null
    };

    private static JsonNode? Response(PlannedApiContract.Operation item, JsonNode data, JsonNode existing)
    {
        if (item.Response is null) return null;
        var type = item.Response.IsGenericType ? item.Response.GetGenericArguments()[0] : item.Response;
        JsonNode value = type.Name switch
        {
            "AgentResponse" => data["agent"]!.DeepClone(),
            "AgentConfigurationResponse" => data["agentConfiguration"]!.DeepClone(),
            "AgentChatResponse" => new JsonObject { ["id"] = ChatId, ["agentId"] = AgentId, ["title"] = item.Id == "AgentChats_Rename" ? "Новое название" : "Диалог с агентом", ["createdAtUtc"] = Date, ["updatedAtUtc"] = Date },
            "ChatMessageResponse" => Message(existing),
            "DocumentResponse" => data["document"]!.DeepClone(),
            "DocumentAdministrationResponse" => new JsonObject { ["document"] = data["document"]!.DeepClone(), ["access"] = data["agentConfiguration"]!["access"]!.DeepClone(), ["knowledgeSourceIds"] = new JsonArray(), ["versionFamilyId"] = null },
            "ProcessingJobResponse" => data["job"]!.DeepClone(),
            "RoleResponse" => new JsonObject { ["id"] = "admin", ["name"] = "Администратор", ["description"] = "Синтетическое описание роли." },
            "UserResponse" => existing["user"]!.DeepClone(),
            "AuditEventResponse" => new JsonObject { ["id"] = "60000000-0000-0000-0000-000000000001", ["actorUserId"] = UserId, ["action"] = "fixture.agent_updated", ["entityType"] = "agent", ["entityId"] = AgentId, ["occurredAtUtc"] = Date, ["requestId"] = "fixture-audit-request" },
            _ => throw new InvalidOperationException("Missing planned fixture for " + type.Name)
        };
        if (item.Id == "AdminAgents_Create") value["status"] = "draft";
        if (item.Id == "AdminDocuments_Register")
        {
            value["document"]!["status"] = "queued";
            value["document"]!["warnings"] = new JsonArray();
        }
        if (item.Id == "AdminDocuments_SetEnabled") value["document"]!["isEnabled"] = false;
        if (item.Id == "AdminJobs_Retry") { value["id"] = "50000000-0000-0000-0000-000000000002"; value["attempt"] = 2; }
        return item.Response.IsGenericType ? new JsonArray(value) : value;
    }

    private static JsonNode SecondPage(JsonNode first, PlannedApiContract.Operation item)
    {
        var value = first[0]!.DeepClone();
        if (item.Page == "cursor") { value["id"] = "9007199254740992"; value["role"] = "user"; value["content"] = "Привет"; }
        else if (item.Id == "AdminRoles_List") { value["id"] = "user"; value["name"] = "Пользователь"; }
        else
        {
            var target = value["document"] ?? value;
            var id = target["id"]!.GetValue<string>();
            target["id"] = id[..^1] + (id[^1] - '0' + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (target["sourceFileId"] is not null) { target["sourceFileId"] = "fixture-source-file-2"; target["fileName"] = "test2.txt"; }
            if (target["name"] is not null) target["name"] = "Явный синтетический элемент";
        }
        return new JsonArray(value);
    }

    private static JsonNode? InvalidRequest(JsonNode? valid, int status)
    {
        if (status != 400 || valid is not JsonObject body) return valid;
        var invalid = body.DeepClone().AsObject();
        invalid.Remove(invalid.First().Key);
        return invalid;
    }

    private static JsonNode Message(JsonNode existing)
    {
        var message = existing["message"]!.DeepClone();
        message["id"] = "9007199254740993";
        message["content"] = "Синтетический ответ агента.";
        message["usedDocuments"] = false;
        message["documentsSearched"] = 0;
        message["sources"] = new JsonArray();
        message["documentLinks"] = new JsonArray();
        return message;
    }

    private static JsonNode Error(int status, string code)
    {
        var result = new JsonObject
        {
            ["type"] = "urn:doc-reader:error:" + code,
            ["title"] = "Синтетический пример ошибки планируемой операции.",
            ["status"] = status,
            ["code"] = code,
            ["requestId"] = "fixture-request"
        };
        if (code == "validation_failed") result["errors"] = new JsonObject { ["body"] = new JsonArray("Недопустимое значение поля.") };
        return result;
    }

    private static JsonNode Issue(string code) => new JsonObject { ["code"] = code, ["message"] = "Синтетический результат обработки." };
    private static JsonObject Select(JsonNode source, params string[] fields) => new(fields.Select(field => new KeyValuePair<string, JsonNode?>(field, source[field]!.DeepClone())));
}
