using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.DTO.Jobs;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace doc_reader.Api.OpenApi;

// Baseline BE-02 business contract used by snapshot tests. Stub controllers are published separately as fixtures.
internal static class PlannedApiContract
{
    internal const string DocumentName = "planned-v1";

    internal sealed record Operation(string Id, string Method, string Path, Type? Request, Type? Response,
        int Success = 200, bool Admin = false, string? Page = null, string? NotFound = null, string? Conflict = null, string? Location = null);

    internal static IReadOnlyList<Operation> Operations { get; } =
    [
        new("Agents_List", "GET", "/api/agents", null, typeof(IReadOnlyList<AgentResponse>), Page: "offset"),
        new("Agents_Get", "GET", "/api/agents/{agentId}", null, typeof(AgentResponse), NotFound: "agent_not_found"),
        new("AdminAgents_List", "GET", "/api/admin/agents", null, typeof(IReadOnlyList<AgentConfigurationResponse>), Admin: true, Page: "offset"),
        new("AdminAgents_Create", "POST", "/api/admin/agents", typeof(SaveAgentRequest), typeof(AgentConfigurationResponse), 201, true, Location: "/api/admin/agents/{agentId}"),
        new("AdminAgents_Get", "GET", "/api/admin/agents/{agentId}", null, typeof(AgentConfigurationResponse), Admin: true, NotFound: "agent_not_found"),
        new("AdminAgents_Update", "PUT", "/api/admin/agents/{agentId}", typeof(SaveAgentRequest), typeof(AgentConfigurationResponse), Admin: true, NotFound: "agent_not_found"),
        new("AgentChats_List", "GET", "/api/agent-chats", null, typeof(IReadOnlyList<AgentChatResponse>), Page: "offset"),
        new("AgentChats_Create", "POST", "/api/agent-chats", typeof(CreateAgentChatRequest), typeof(AgentChatResponse), 201, NotFound: "agent_not_found", Location: "/api/agent-chats/{chatId}"),
        new("AgentChats_Get", "GET", "/api/agent-chats/{chatId}", null, typeof(AgentChatResponse), NotFound: "chat_not_found"),
        new("AgentChats_Rename", "PATCH", "/api/agent-chats/{chatId}", typeof(RenameChatRequest), typeof(AgentChatResponse), NotFound: "chat_not_found"),
        new("AgentChats_Delete", "DELETE", "/api/agent-chats/{chatId}", null, null, 204, NotFound: "chat_not_found"),
        new("AgentMessages_List", "GET", "/api/agent-chats/{chatId}/messages", null, typeof(IReadOnlyList<ChatMessageResponse>), Page: "cursor", NotFound: "chat_not_found"),
        new("AgentMessages_Send", "POST", "/api/agent-chats/{chatId}/messages", typeof(SendChatMessageRequest), typeof(ChatMessageResponse), NotFound: "chat_not_found"),
        new("Documents_List", "GET", "/api/documents", null, typeof(IReadOnlyList<DocumentResponse>), Page: "offset"),
        new("Documents_Get", "GET", "/api/documents/{documentId}", null, typeof(DocumentResponse), NotFound: "document_not_found"),
        new("AdminDocuments_List", "GET", "/api/admin/documents", null, typeof(IReadOnlyList<DocumentAdministrationResponse>), Admin: true, Page: "offset"),
        new("AdminDocuments_Register", "POST", "/api/admin/documents", typeof(RegisterDocumentRequest), typeof(DocumentAdministrationResponse), 201, true,
            NotFound: "source_file_not_found", Conflict: "document_already_registered", Location: "/api/admin/documents/{documentId}"),
        new("AdminDocuments_Get", "GET", "/api/admin/documents/{documentId}", null, typeof(DocumentAdministrationResponse), Admin: true, NotFound: "document_not_found"),
        new("AdminDocuments_SetEnabled", "PUT", "/api/admin/documents/{documentId}/enabled", typeof(SetDocumentEnabledRequest), typeof(DocumentAdministrationResponse), Admin: true, NotFound: "document_not_found"),
        new("AdminDocuments_SetAccess", "PUT", "/api/admin/documents/{documentId}/access", typeof(SetDocumentAccessRequest), typeof(DocumentAdministrationResponse), Admin: true, NotFound: "document_not_found"),
        new("Jobs_List", "GET", "/api/jobs", null, typeof(IReadOnlyList<ProcessingJobResponse>), Page: "offset"),
        new("Jobs_Get", "GET", "/api/jobs/{jobId}", null, typeof(ProcessingJobResponse), NotFound: "job_not_found"),
        new("AdminJobs_Retry", "POST", "/api/admin/jobs/retry", typeof(RetryProcessingJobRequest), typeof(ProcessingJobResponse), 202, true,
            NotFound: "job_not_found", Conflict: "job_not_retryable", Location: "/api/jobs/{jobId}"),
        new("AdminRoles_List", "GET", "/api/admin/roles", null, typeof(IReadOnlyList<RoleResponse>), Admin: true, Page: "offset"),
        new("AdminUsers_SetRole", "PUT", "/api/admin/users/{userId}/role", typeof(SetUserRoleRequest), typeof(UserResponse), Admin: true,
            NotFound: "user_not_found", Conflict: "last_administrator"),
        new("AuditEvents_List", "GET", "/api/admin/audit-events", null, typeof(IReadOnlyList<AuditEventResponse>), Admin: true, Page: "offset")
    ];

    internal static void AddDocument(IServiceCollection services)
    {
        services.AddOpenApi(DocumentName, options =>
        {
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
            options.ShouldInclude = _ => false;
            options.AddSchemaTransformer<ApiSchemaTransformer>();
            options.AddSchemaTransformer((schema, context, _) =>
            {
                DescribeRequiredFields(schema, context.JsonTypeInfo.Type);
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer(async (document, context, cancellationToken) =>
            {
                document.Info = new OpenApiInfo
                {
                    Title = "Geo-AI planned HTTP contract (NOT IMPLEMENTED)",
                    Version = "v1",
                    Description = "Планируемый контракт для mock-потребителей. Ни одна операция этого документа не реализована. " +
                        "Реализованные операции описаны отдельно в openapi.v1.json. Пагинация и настройки модели используют параметры окружения; SLA и сроки хранения не назначены."
                };
                document.Extensions = new Dictionary<string, IOpenApiExtension> { ["x-availability"] = new JsonNodeExtension(JsonValue.Create("planned")!) };
                document.Servers = [new OpenApiServer { Url = "/", Description = "Адрес задаёт mock-потребитель; этот документ не включает endpoint в работающий сервер." }];
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes = SecuritySchemes();
                var error = await context.GetOrCreateSchemaAsync(typeof(ApiErrorResponse), cancellationToken: cancellationToken);
                document.AddComponent(nameof(ApiErrorResponse), error);
                foreach (var item in Operations)
                {
                    if (!document.Paths.TryGetValue(item.Path, out var pathItem)) document.Paths[item.Path] = pathItem = new OpenApiPathItem();
                    var path = (OpenApiPathItem)pathItem;
                    var operation = new OpenApiOperation
                    {
                        OperationId = item.Id,
                        Summary = item.Id,
                        Description = "НЕ РЕАЛИЗОВАНО. " + Access(item) + Semantics(item.Id),
                        Extensions = new Dictionary<string, IOpenApiExtension> { ["x-availability"] = new JsonNodeExtension(JsonValue.Create("planned")!) },
                        Parameters = Parameters(item),
                        Responses = new OpenApiResponses(),
                        Security = [Security(item, document)]
                    };
                    if (item.Request is not null) operation.RequestBody = new OpenApiRequestBody
                    {
                        Required = true,
                        Content = new Dictionary<string, OpenApiMediaType> { ["application/json"] = new() { Schema = await DtoSchema(item.Request) } }
                    };
                    var success = new OpenApiResponse { Description = item.Success == 202 ? "Задание принято; результат ещё не готов." : "Успешный ответ планируемой операции.", Headers = Headers(item) };
                    if (item.Response is not null) success.Content = new Dictionary<string, OpenApiMediaType>
                    {
                        ["application/json"] = new() { Schema = await DtoSchema(item.Response) }
                    };
                    operation.Responses[item.Success.ToString(System.Globalization.CultureInfo.InvariantCulture)] = success;
                    var errors = new Dictionary<int, string> { [400] = "validation_failed / invalid_request / invalid_csrf_token", [401] = "authentication_required", [500] = "internal_error", [503] = "service_unavailable" };
                    errors[403] = "access_denied";
                    if (item.NotFound is not null) errors[404] = item.NotFound;
                    if (item.Id == "AdminUsers_SetRole") errors[404] += " / role_not_found";
                    if (item.Conflict is not null) errors[409] = item.Conflict;
                    if (item.Request is not null) errors[415] = "unsupported_media_type";
                    if (item.Id == "AgentMessages_Send") { errors[400] += " / no_readable_documents"; errors[503] = "chat_generation_failed"; }
                    foreach (var failure in errors) operation.Responses[failure.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)] = new OpenApiResponse
                    {
                        Description = failure.Value,
                        Headers = Headers(null),
                        Content = new Dictionary<string, OpenApiMediaType> { ["application/problem+json"] = new() { Schema = new OpenApiSchemaReference(nameof(ApiErrorResponse), document) } }
                    };
                    path.Operations ??= [];
                    path.Operations[new HttpMethod(item.Method)] = operation;
                }

                async Task<IOpenApiSchema> DtoSchema(Type type)
                {
                    if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
                        return new OpenApiSchema { Type = JsonSchemaType.Array, Items = await DtoSchema(type.GetGenericArguments()[0]) };
                    if (document.Components.Schemas?.ContainsKey(type.Name) != true)
                        document.AddComponent(type.Name, await context.GetOrCreateSchemaAsync(type, cancellationToken: cancellationToken));
                    return new OpenApiSchemaReference(type.Name, document);
                }
            });
        });
    }

    private static void DescribeRequiredFields(OpenApiSchema schema, Type type)
    {
        if (schema.Properties is null || type.Namespace?.StartsWith("doc_reader.Application.DTO.", StringComparison.Ordinal) != true) return;
        var nullability = new NullabilityInfoContext();
        var parameters = type.GetConstructors().OrderByDescending(value => value.GetParameters().Length).FirstOrDefault()?.GetParameters() ?? [];
        foreach (var parameter in parameters.Where(value => !value.HasDefaultValue))
        {
            var name = JsonNamingPolicy.CamelCase.ConvertName(parameter.Name!);
            if (schema.Properties.TryGetValue(name, out var property))
            {
                if (nullability.Create(parameter).ReadState == NullabilityState.Nullable)
                {
                    if (property.Type?.HasFlag(JsonSchemaType.Null) != true)
                        schema.Properties[name] = new OpenApiSchema { AnyOf = [property, new OpenApiSchema { Type = JsonSchemaType.Null }] };
                    continue;
                }
                (schema.Required ??= new HashSet<string>()).Add(name);
                if (property is OpenApiSchema actual && actual.Type.HasValue) actual.Type &= ~JsonSchemaType.Null;
                if (parameter.ParameterType == typeof(Guid) && property is OpenApiSchema uuid)
                    uuid.Not = new OpenApiSchema { Enum = [JsonValue.Create(Guid.Empty.ToString())!] };
            }
        }
    }

    private static Dictionary<string, IOpenApiSecurityScheme> SecuritySchemes() => new()
    {
        ["SessionCookie"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Cookie, Name = "doc-reader.session" },
        ["CsrfToken"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-CSRF-TOKEN", Description = "Получить с cookie через действующий GET /api/auth/csrf; после login обновить." },
        ["CsrfCookie"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Cookie, Name = "doc-reader.csrf" }
    };

    private static OpenApiSecurityRequirement Security(Operation item, OpenApiDocument document)
    {
        var security = new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("SessionCookie", document)] = [] };
        if (item.Method != "GET")
        {
            security[new OpenApiSecuritySchemeReference("CsrfToken", document)] = [];
            security[new OpenApiSecuritySchemeReference("CsrfCookie", document)] = [];
        }
        return security;
    }

    private static List<IOpenApiParameter> Parameters(Operation item)
    {
        var result = new List<IOpenApiParameter>();
        foreach (var segment in item.Path.Split('/').Where(value => value.StartsWith('{')))
            result.Add(new OpenApiParameter
            {
                Name = segment.Trim('{', '}'),
                In = ParameterLocation.Path,
                Required = true,
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid", Not = new OpenApiSchema { Enum = [JsonValue.Create(Guid.Empty.ToString())!] } },
                Description = "Непустой UUID; неверное значение 400, неизвестный или недоступный ресурс 404."
            });
        if (item.Page is not null)
        {
            result.Add(new OpenApiParameter
            {
                Name = "limit",
                In = ParameterLocation.Query,
                Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1" },
                Description = "По умолчанию API_DEFAULT_PAGE_SIZE; максимум API_MAX_PAGE_SIZE. Превышение, пустое/повторное значение — 400. Числа задаются конфигурацией, не этим контрактом."
            });
            result.Add(item.Page == "cursor"
                ? new OpenApiParameter { Name = "beforeMessageId", In = ParameterLocation.Query, Schema = ApiSchemaTransformer.MessageIdSchema(), Description = "Исключающая граница, строковый Int64 из X-Next-Cursor; история по возрастанию ID внутри страницы." }
                : new OpenApiParameter { Name = "offset", In = ParameterLocation.Query, Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "0", Default = JsonValue.Create(0) }, Description = "offset + фактический limit не превышает Int32.MaxValue. Пустое/повторное значение — 400. Список не является снимком." });
        }
        result.Add(new OpenApiParameter { Name = "X-Request-ID", In = ParameterLocation.Header, Schema = new OpenApiSchema { Type = JsonSchemaType.String }, Description = "Как в действующем API: 1–64 ASCII A–Z/a–z/0–9/_.-; неверный или отсутствующий заменяется." });
        return result;
    }

    private static Dictionary<string, IOpenApiHeader> Headers(Operation? item)
    {
        var headers = new Dictionary<string, IOpenApiHeader> { ["X-Request-ID"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String }, Description = "Совпадает с requestId ошибки." } };
        if (item?.Location is not null) headers["Location"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" }, Description = item.Location };
        if (item?.Page is not null)
        {
            headers["X-Page-Limit"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1" } };
            headers["X-Has-More"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.Boolean } };
            headers[item.Page == "cursor" ? "X-Next-Cursor" : "X-Next-Offset"] = new OpenApiHeader
            {
                Schema = item.Page == "cursor" ? ApiSchemaTransformer.MessageIdSchema() : new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "0" },
                Description = "Присутствует только при X-Has-More=true."
            };
        }
        return headers;
    }

    private static string Access(Operation item) => item.Id switch
    {
        "AuditEvents_List" => "Требуется admin или auditor и явно назначенная область аудита; только чтение. ",
        _ when item.Id.StartsWith("AdminDocuments_", StringComparison.Ordinal) || item.Id == "AdminJobs_Retry"
            => "Требуется admin или knowledge_admin и назначенный источник; доступ к содержимому проверяется отдельно. ",
        _ when item.Admin => "Требуется admin; управление системой не предоставляет доступа к чужому содержимому. ",
        _ => "Требуется пользовательская возможность (user/department_head/knowledge_admin/admin) и явный доступ к ресурсу. "
    };

    private static string Semantics(string id) => id switch
    {
        "Agents_List" => "Только разрешённые active-агенты; порядок name ASC, id ASC, массив и offset-пагинация.",
        "Agents_Get" or "AgentChats_Create" => "Неактивный или недоступный агент скрывается как agent_not_found. AgentId передаётся в теле создания диалога.",
        "AdminAgents_List" => "Все состояния агентов; name ASC, id ASC; системные инструкции доступны только admin.",
        "AdminAgents_Create" or "AdminAgents_Update" => "Полная конфигурация через SaveAgentRequest. ID, версия инструкций, автор и время назначаются сервером. Численные параметры nullable, без придуманных границ/defaults.",
        "AgentChats_List" => "Только свои диалоги; updatedAtUtc DESC, id ASC; массив и offset-пагинация.",
        "AgentMessages_List" => "Только свой диалог; сообщения completed/pending/failed, Int64 ID строкой. sources остаётся массивом имён файлов.",
        "AgentMessages_Send" => "Один JSON после генерации, без SSE/202; успешное сохранённое assistant-сообщение completed. Сбой 503/chat_generation_failed сохраняет failed в истории. Изменение агента уже созданного диалога не предусмотрено.",
        "Documents_List" => "Только разрешённые документы, fileName ASC, id ASC; массив и offset-пагинация. Отключение поиска не означает удаление документа или снятие доступа.",
        "AdminDocuments_List" => "Административные представления с доступами; document.fileName ASC, document.id ASC.",
        "AdminDocuments_Register" => "Регистрация существующего sourceFileId, не бинарная загрузка. 201 — создан реестр документа; status=queued и lastJobId указывают на запланированную индексацию, а не готовность поиска. Повтор sourceFileId — 409.",
        "AdminDocuments_SetEnabled" => "Меняется только участие документа в поиске; возвращается полное административное представление.",
        "AdminDocuments_SetAccess" => "Полная замена AccessPolicy. Возвращается административное представление; AD SID не используются.",
        "Jobs_List" => "Только задания разрешённых документов, createdAtUtc DESC, id ASC; массив и offset-пагинация.",
        "Jobs_Get" => "Состояние document_indexing; polling по этому URL. Интервал, дедлайн и SLA не назначены. failure/warnings — результат обработки, не HTTP-ошибка.",
        "AdminJobs_Retry" => "Только failed-задание. 202 возвращает новое queued-задание с новым ID, тем же documentId и attempt=предыдущее+1; Location ведёт на новое задание. Иное состояние — 409/job_not_retryable. Численный предел повторов не назначен.",
        "AdminRoles_List" => "Роли user, department_head, knowledge_admin, admin, auditor; id ASC. Роль не заменяет назначение доступа к ресурсу.",
        "AdminUsers_SetRole" => "roleId из справочника ролей; неизвестная роль — 404/role_not_found. Нельзя понизить последнего admin (409/last_administrator). Сессии изменённого пользователя отзываются.",
        "AuditEvents_List" => "occurredAtUtc DESC, id ASC; массив и offset-пагинация. action/entityType — непрозрачные строки, не enum. Полные prompts, документы, пароли и хэши отсутствуют.",
        _ => "Поля запроса соответствуют DTO; непереданные nullable/default поля используют null/default. Ошибки — общий application/problem+json без stack trace."
    };
}
