using System.Globalization;
using System.Text.Json.Nodes;
using doc_reader.Application.DTO.Errors;
using doc_reader.Api.Errors;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using doc_reader.Api.Fixtures;

namespace doc_reader.Api.OpenApi;

internal sealed class ApiOperationTransformer(PaginationOptions pagination) : IOpenApiOperationTransformer
{
    internal const string SessionScheme = "SessionCookie";
    internal const string CsrfScheme = "CsrfToken";
    internal const string CsrfCookieScheme = "CsrfCookie";

    public async Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (context.Description.ActionDescriptor is not ControllerActionDescriptor action) return;
        var document = context.Document ?? throw new InvalidOperationException("An OpenAPI document is required to describe operations.");

        operation.OperationId = action.ControllerName + "_" + action.ActionName;
        var metadata = action.EndpointMetadata;
        var authorized = !metadata.OfType<IAllowAnonymous>().Any(); // The API has a fallback authorization policy.
        var unsafeRequest = context.Description.HttpMethod is not ("GET" or "HEAD" or "OPTIONS");
        var hasBody = context.Description.ParameterDescriptions.Any(parameter => parameter.Source == BindingSource.Body);
        var roles = metadata.OfType<IAuthorizeData>().Select(value => value.Roles).Where(value => !string.IsNullOrEmpty(value)).ToArray();
        var policies = metadata.OfType<IAuthorizeData>().Select(value => value.Policy).Where(value => !string.IsNullOrEmpty(value)).ToArray();
        var requirement = new OpenApiSecurityRequirement();
        if (authorized) requirement[new OpenApiSecuritySchemeReference(SessionScheme, document)] = [];
        if (unsafeRequest)
        {
            requirement[new OpenApiSecuritySchemeReference(CsrfScheme, document)] = [];
            requirement[new OpenApiSecuritySchemeReference(CsrfCookieScheme, document)] = [];
        }
        operation.Security = requirement.Count == 0 ? [] : [requirement];
        if (roles.Length > 0) operation.Description = $"Требуется роль: {string.Join(", ", roles)}.";
        if (policies.Length > 0)
        {
            var allowed = doc_reader.Domain.Authorization.SystemRoles.All.Where(role => policies.All(policy =>
                doc_reader.Application.Authorization.Permissions.Allows(role, policy!)) &&
                roles.All(requirement => requirement!.Split(',').Contains(role)));
            operation.Description = $"Требуется разрешение: {string.Join(", ", policies)}; роли: {string.Join(", ", allowed)}. Роль не предоставляет автоматический доступ к чужим ресурсам.";
        }

        operation.Responses ??= new OpenApiResponses();
        var errors = new HashSet<int> { 500 };
        var fixture = metadata.OfType<FixtureEndpointAttribute>().SingleOrDefault();
        if (fixture is not null)
        {
            operation.OperationId = fixture.OperationId;
            operation.Description += " ЗАГЛУШКА: бизнес-логика НЕ РЕАЛИЗОВАНА. При API_FIXTURES_ENABLED=true возвращает статические фикстуры без сохранения данных; иначе 501/not_implemented. Назначения отдельных ресурсов не моделируются. ";
            operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
            operation.Extensions["x-implementation"] = new JsonNodeExtension(JsonValue.Create("fixture")!);
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "X-Fixture-Scenario",
                In = ParameterLocation.Header,
                Description = "Необязательный ID сценария этой операции, например Agents_List.empty. Неизвестный или чужой сценарий — 400.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            });
            errors.Add(501);
            errors.UnionWith(ApiFixtureResponses.StatusCodes(fixture.OperationId).Where(status => status >= 400));
        }
        if (unsafeRequest || context.Description.ParameterDescriptions.Any(parameter => parameter.Source != BindingSource.Services)) errors.Add(400);
        if (authorized) errors.Add(401);
        if (authorized || action.ControllerName == "Auth") errors.Add(403);
        if (action.ControllerName == "Users" && action.ActionName is "GetChats" or "GetMessages")
            operation.Description += " История доступна только владельцу; чужая история скрывается через 404, включая запросы администратора.";
        if (hasBody) errors.UnionWith([413, 415]);
        foreach (var status in operation.Responses.Keys.Where(key => int.TryParse(key, out var code) && code >= 400))
            errors.Add(int.Parse(status, CultureInfo.InvariantCulture));

        var errorSchema = await context.GetOrCreateSchemaAsync(typeof(ApiErrorResponse), cancellationToken: cancellationToken);
        if (document.Components?.Schemas?.ContainsKey(nameof(ApiErrorResponse)) != true)
            document.AddComponent(nameof(ApiErrorResponse), errorSchema);
        foreach (var status in errors)
            operation.Responses[status.ToString(CultureInfo.InvariantCulture)] = new OpenApiResponse
            {
                Description = status == 409 && action.ControllerName == "AdminDocuments" && action.ActionName == "Register"
                    ? "document_already_registered / document_version_changed / source_file_changed / document_reference_conflict"
                    : ErrorDescription(status),
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/problem+json"] = new() { Schema = new OpenApiSchemaReference(nameof(ApiErrorResponse), document) }
                }
            };

        operation.Parameters ??= [];
        foreach (var parameter in operation.Parameters.OfType<OpenApiParameter>().Where(parameter => parameter.In == ParameterLocation.Path && parameter.Schema?.Format == "uuid"))
        {
            parameter.Schema = new OpenApiSchema
            {
                Type = JsonSchemaType.String,
                Format = "uuid",
                Not = new OpenApiSchema { Enum = [JsonValue.Create(Guid.Empty.ToString())!] }
            };
            parameter.Description = "Непустой UUID. Неверный формат или Guid.Empty — 400; отсутствующий или недоступный ресурс — 404.";
        }
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = "X-Request-ID",
            In = ParameterLocation.Header,
            Description = "Необязательный ID: 1–64 ASCII-символа A–Z, a–z, 0–9, -, _, .; неверный или отсутствующий заменяется сервером.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        });
        foreach (var response in operation.Responses.Values.OfType<OpenApiResponse>())
        {
            response.Headers ??= new Dictionary<string, IOpenApiHeader>();
            response.Headers["X-Request-ID"] = Header("Идентификатор запроса; в ошибке совпадает с requestId.", new OpenApiSchema
            {
                Type = JsonSchemaType.String,
                MinLength = 1,
                MaxLength = 64,
                Pattern = "^[A-Za-z0-9_.-]+$"
            });
        }

        var pageType = action.Parameters.Select(parameter => parameter.ParameterType).FirstOrDefault(type => typeof(PageRequest).IsAssignableFrom(type));
        if (pageType is not null) DescribePagination(operation, pageType);
        if (action.ControllerName == "Chats" && action.ActionName == "CreateChat")
            operation.Responses["201"].Headers!["Location"] = Header("URL созданного диалога.", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" });
        if (action.ControllerName == "AgentChats" && action.ActionName == "Create")
        {
            operation.Responses["201"].Headers!["Location"] = Header("Маршрут карточки созданного диалога, доступный только владельцу с текущим назначением на агента.", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" });
            operation.Description += " Диалог сохраняется за текущим пользователем с последней активной назначенной версией агента. Исполнение агента остаётся отдельным сценарием.";
        }
        if (action.ControllerName == "AdminAgents")
        {
            operation.Description += " Только admin. Изменение добавляет неизменяемую версию; прежние диалоги сохраняют свою привязку. Чтение версии проверяет одновременно agentId и versionId. DELETE без диалогов удаляет версии/назначения с атомарным аудитом; при наличии диалогов — 409/conflict.";
            if (action.ActionName == "Create") operation.Responses["201"].Headers!["Location"] =
                Header("URL карточки созданного агента.", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" });
        }
        if (action.ControllerName == "AdminKnowledgeSources")
        {
            operation.Description += " Роль и текущее прямое/групповое назначение обязательны, в том числе для admin; выборка фильтруется до пагинации. Метаданные не изменяют ACL. Создание и выдача ACL — полномочия admin; источник без собственного назначения после создания может быть недоступен создателю по GET. Удаление только admin с назначением и без ссылок документов/версий/заданий; иначе 409/conflict. Изменения и аудит атомарны.";
            if (action.ActionName == "Create") operation.Responses["201"].Headers!["Location"] = Header("URL карточки; для GET требуется назначение на источник.", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" });
        }
        if (action.ControllerName is "AdminGroups" or "AdminRoles")
        {
            operation.Description += " Только admin с актуальной ролью; список фильтруется до пагинации. Группы упорядочены по id, роли — по id ASC. Переименование не меняет членство или ACL; членство меняется отдельной командой. Группа с ресурсными назначениями не удаляется (409), иначе удаляются группа и членство с атомарным аудитом. Справочник ролей доступен только для чтения; одинаковые отображаемые имена групп не заменяют UUID и не объединяют группы.";
            if (action.ControllerName == "AdminGroups" && action.ActionName == "Create") operation.Responses["201"].Headers!["Location"] = Header("URL созданной группы.", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" });
        }
        if (action.ControllerName is "Jobs" or "AdminJobs")
        {
            operation.Description += " Admin/knowledge_admin с актуальным прямым/групповым назначением источника и текущей связью документа. ACL применяется до пагинации; метаданные задания не дают читать документ. Закрытый/неизвестный ID — 404. Постановка требует включённых документа/источника и сохранённых фрагментов; knowledgeSourceId необязателен только при одном доступном источнике, неоднозначность — 409. Retry создаёт новую попытку только для последнего failed; активное задание — 409. Очередь и аудит атомарны; фоновый обработчик индексирует подготовленные фрагменты, 202 не означает завершённую индексацию.";
            if (action.ControllerName == "AdminJobs") operation.Responses["202"].Headers!["Location"] = Header("URL карточки поставленного задания; чтение требует актуального назначения источника.", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" });
        }
        if (action.ControllerName == "AdminDocuments" && action.ActionName == "Retry")
            operation.Responses["202"].Headers!["Location"] = Header("URL задания; чтение требует назначения источника.", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" });
        if (action.ControllerName == "Auth" && action.ActionName is "Csrf" or "Login" or "Logout")
            operation.Responses[action.ActionName == "Logout" ? "204" : "200"].Headers!["Set-Cookie"] =
                Header("Сессионная или CSRF-cookie; HttpOnly. Logout удаляет сессионную cookie.", new OpenApiSchema { Type = JsonSchemaType.String });

        if (action.ControllerName == "Documents" && action.ActionName == "Download")
        {
            var success = operation.Responses["200"];
            success.Content!["application/octet-stream"].Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" };
            success.Headers!["Content-Disposition"] = Header("attachment; безопасное имя файла без каталогов.", new OpenApiSchema { Type = JsonSchemaType.String });
            success.Headers["X-Content-Type-Options"] = Header("nosniff", new OpenApiSchema { Type = JsonSchemaType.String });
            operation.Description += " Исходные байты зарегистрированного документа; повторная проверка прав и хэша перед выдачей. Закрытый/отсутствующий/изменённый файл — 404/not_found; недоступное хранилище — 503/service_unavailable. Кэширование, Range и условная выдача без повторной авторизации не используются.";
        }
        if (action.ControllerName == "AgentChats" && action.ActionName == "Export")
        {
            operation.Responses["200"].Headers!["Content-Disposition"] = Header("attachment; chat-{chatId}.txt, UTF-8.", new OpenApiSchema { Type = JsonSchemaType.String });
            operation.Description += " Полная разрешённая история проверяется до начала ответа. Отзыв документа — 403/access_denied, чужой/недоступный диалог — 404/not_found. Выдаётся text/plain как attachment, без кэширования.";
        }

        if (action.ControllerName == "Query" && action.ActionName == "Query")
            operation.Description = "Синхронный HTTP-ответ: дождитесь одного application/json после генерации. SSE, поток токенов и 202 Accepted не используются. " +
                "Диалог и сообщения не сохраняются. Прочие сбои генерации — 503/query_failed.";
        if (action.ControllerName == "Chats" && action.ActionName == "SendMessage")
        {
            operation.Description = "По умолчанию дождитесь одного application/json после генерации: сохранённое сообщение assistant со status=completed. " +
                "Accept: application/x-ndjson включает поток JSON-строк: delta (content), затем completed (message). " +
                "После начала потока ошибка передаётся событием error (error с requestId), HTTP-статус остаётся 200. " +
                "До начала потока ошибки возвращаются как application/problem+json. Незавершённый поток без completed означает прерывание; POST автоматически не повторять. " +
                "История содержит также pending/failed; при прерывании часть ответа сохраняется только при действующем доступе.";
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "Accept",
                In = ParameterLocation.Header,
                Description = "application/x-ndjson для потоковой выдачи; application/json для полного ответа.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [JsonValue.Create("application/json")!, JsonValue.Create("application/x-ndjson")!] }
            });
            operation.Responses["200"].Content!["application/x-ndjson"] = new OpenApiMediaType
            {
                Schema = new OpenApiSchema
                {
                    OneOf =
                    [
                        StreamEvent("delta", "content", new OpenApiSchema { Type = JsonSchemaType.String }),
                        StreamEvent("completed", "message", await context.GetOrCreateSchemaAsync(typeof(doc_reader.Application.DTO.Chats.ChatMessageResponse), cancellationToken: cancellationToken)),
                        StreamEvent("error", "error", new OpenApiSchemaReference(nameof(ApiErrorResponse), document))
                    ]
                }
            };
        }
        if ((action.ControllerName, action.ActionName) is ("Chats", "SendMessage") or ("Query", "Query"))
            operation.Description += " Сессия, роль и доступ к документам проверяются перед поиском/моделью и выдачей результата. " +
                "Отзыв доступа — 403/access_denied до начала ответа; после начала потока — событие error/access_denied без новых токенов. Уже отправленные данные нельзя отозвать.";
        if (action.ControllerName == "AdminDocumentFiles")
            operation.Description += " Только admin: метаданные поддерживаемых файлов DOCUMENT_ROOT, без чтения содержимого. sourceFileId — защищённая непрозрачная ссылка для POST /api/admin/documents, не путь/UUID документа и не право скачивания. Привязана к папке, размеру и modifiedAt; повторный листинг может изменить представление. TTL не назначен. Ссылки/junction не обходятся. 503/service_unavailable — хранилище недоступно.";
        if (action.ControllerName == "AdminDocuments" && action.ActionName == "Register")
            operation.Description += " Только admin, CSRF обязателен. sourceFileId из GET /api/admin/document-files; владелец — текущий пользователь. Снимок байтов определяет хэш/метаданные/фрагменты; изменение размера/mtime выбора — 409/source_file_changed. Неверная ссылка — 400/invalid_source_file; нет текста — 400/no_readable_documents; файл недоступен — 503/service_unavailable. Путь уже зарегистрирован — 409/document_already_registered; неизвестная ссылка ACL/источника — 409/document_reference_conflict. Документ, фрагменты, ACL, источники и аудит сохраняются атомарно. 201 не означает индексацию: задание автоматически не создаётся. В ответе document.sourceFileId — UUID зарегистрированного документа, а не ссылка выбора. Фикстуры игнорируются.";
        if (action.ControllerName == "AdminDocuments" && action.ActionName == "SetEnabled")
            operation.Description += " admin — любой документ; knowledge_admin — только при назначении всех текущих источников, прямо или через группы. Без источников — только admin. isEnabled обязателен, только boolean. Неизвестный/неназначенный документ — 404/not_found. Роль, членство, ACL источников и связи защищены блокировками до commit. Изменение повышает accessVersion и атомарно пишет аудит; повтор того же состояния — no-op. Отключённый документ не выдаётся при чтении/скачивании и повторной проверке источников истории/RAG. Файл, фрагменты, ACL, связи и индекс не удаляются; задачи индексации не создаются. Фикстуры игнорируются.";
        if (action.ControllerName == "AdminDocuments" && action.ActionName == "SetSources")
            operation.Description += " Только admin, CSRF обязателен. knowledgeSourceIds — обязательный список непустых UUID; [] снимает связи, дубли объединяются. Неизвестный документ — 404/not_found, неизвестный источник — 409/conflict с полным откатом. Отключённые источники допустимы для администрирования. Роль и документ блокируются до commit; полная замена повышает accessVersion и пишет аудит. Тот же набор — no-op. В ответе и административных GET knowledgeSourceIds содержит текущие связи. Источники не дают права чтения документа. Файл, фрагменты, ACL и задания не удаляются; обновление индекса/постановка задания не выполняются. Фикстуры игнорируются.";
        if (action.ControllerName == "AdminDocuments" && action.ActionName == "Refresh")
            operation.Description += " admin / knowledge_admin всех источников. Перед постановкой проверяется доступ и вычисляется хэш файла; извлечение и разбиение выполняет worker. 202/queued и Location означают сохранённое задание. Нужен включённый документ и явно назначенный включённый источник даже для admin. knowledgeSourceId в query необязателен, если подходящий источник ровно один; неоднозначность/активная попытка — 409. Нет объекта/назначения — 404. Ошибки извлечения доступны в статусе задания. Worker повторно проверяет права и версию; credentials/claimToken не выдаются.";
        if (action.ControllerName == "AdminDocuments" && action.ActionName == "RemoveIndex")
            operation.Description += " admin / knowledge_admin всех источников, без источников — только admin. Удаляет векторы только данного документа; файл, метаданные, ACL и фрагменты сохраняются. Сначала сохраняется новая версия доступа и намерение удаления, затем Qdrant подтверждает удаление и пишется аудит успеха. Ошибка Qdrant — 503 с сохранением защитной версии, допустим повтор. PostgreSQL/Qdrant не образуют общую транзакцию. Устаревшие задания/индексы ограждены версией. Разрешённый будущий RAG может заново построить индекс. Фикстуры игнорируются.";
        if (action.ControllerName == "AdminDocuments" && action.ActionName is "List" or "Get")
            operation.Description += " Чтение метаданных и ACL: admin видит все документы, knowledge_admin — только при назначении всех текущих источников прямо или через группы. Без источников — только admin. Отключённые документы/источники доступны для администрирования. Назначения фильтруются до пагинации и проверяются снова перед выдачей. Это не разрешение на текст/скачивание. Физические пути и внутренние данные обработки не выдаются. Последнее задание для knowledge_admin выбирается только из текущих назначенных источников документа. Фикстуры игнорируются.";
        if (action.ControllerName == "AgentMessages" && action.ActionName == "Send")
            operation.Description = "Синхронный полный JSON сохранённого assistant. Используются закреплённые модель/инструкции/параметры и источники версии. Настройки тела не заменяют конфигурацию. Текущий ACL, роль, сессия и документы проверяются до поиска/модели и после генерации; отзыв — 403/access_denied без текста, ошибка модели — 503/chat_generation_failed. Инструменты не исполняются; responseFormat передаётся как инструкция, без гарантии структурированного вывода.";
        if ((action.ControllerName, action.ActionName) is ("Chats", "SendMessage") or ("AgentMessages", "Send"))
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "Idempotency-Key",
                In = ParameterLocation.Header,
                Required = false,
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
                Description = "Непустой UUID D. Один ключ на логическую попытку в чате. То же тело возвращает сохранённый успех/ошибку; другое — 409/idempotency_conflict. Pending — 409/message_request_in_progress, без повторной модели. Без ключа дедупликации нет."
            });
            operation.Description += " Повтор с Idempotency-Key заново проверяет текущий доступ к чату и источникам. После удаления чата ключ не воскрешает историю; сроки автоочистки не назначены. NDJSON replay выдаёт только completed, без повторных delta. Новый requestId относится к новому HTTP-запросу.";
            operation.Responses["409"].Content!["application/problem+json"].Examples = new[]
                { ApiErrors.IdempotencyConflict, ApiErrors.MessageRequestInProgress, ApiErrors.MessageResultUnavailable, ApiErrors.MessageRequestInterrupted }
                .ToDictionary(error => error.Code, error => (IOpenApiExample)new OpenApiExample
                {
                    Value = new JsonObject
                    {
                        ["type"] = "urn:doc-reader:error:" + error.Code,
                        ["title"] = error.Title,
                        ["status"] = error.Status,
                        ["code"] = error.Code,
                        ["requestId"] = "example-idempotent-request"
                    }
                });
        }
        if ((action.ControllerName, action.ActionName) is ("Chats", "SendMessage") or ("Query", "Query") or ("AgentMessages", "Send"))
        {
            operation.Description += " Контекст ограничивается на backend с резервом ответа; 400/context_limit_exceeded означает, что запрос/инструкции не помещаются. Текст ошибки не содержит prompt. Оценка UTF-8 консервативная, не точный токенизатор модели.";
            operation.Description += " Ошибки inference: 503/inference_overloaded (очередь заполнена или runtime вернул 429), " +
                "inference_queue_timeout (ожидание), inference_deadline_exceeded (общий бюджет), inference_timeout (HTTP timeout runtime), " +
                "inference_unavailable (соединение/отказ HTTP runtime). После начала NDJSON — error с тем же code/status/requestId, без completed. " +
                "Автоматического повтора POST нет; частичный ответ не является завершённым. Отмена клиента не преобразуется в 503. Retry-After не задан: время восстановления неизвестно.";
            operation.Responses["503"].Content!["application/problem+json"].Examples = ApiErrors.InferenceFailures.ToDictionary(
                error => error.Code, error => (IOpenApiExample)new OpenApiExample
                {
                    Value = new JsonObject
                    {
                        ["type"] = "urn:doc-reader:error:" + error.Code,
                        ["title"] = error.Title,
                        ["status"] = error.Status,
                        ["code"] = error.Code,
                        ["requestId"] = "example-inference-request"
                    }
                });
            operation.Responses["400"].Content!["application/problem+json"].Examples ??= new Dictionary<string, IOpenApiExample>();
            operation.Responses["400"].Content!["application/problem+json"].Examples!["context_limit_exceeded"] = new OpenApiExample
            {
                Value = new JsonObject
                {
                    ["type"] = "urn:doc-reader:error:context_limit_exceeded",
                    ["title"] = ApiErrors.ContextLimitExceeded.Title,
                    ["status"] = 400,
                    ["code"] = "context_limit_exceeded",
                    ["requestId"] = "example-context-request"
                }
            };
        }
        if (action.ControllerName == "Health")
            operation.Description = "Проверка возвращает только общий статус и request ID; подробности зависимостей доступны администратору. Она не подтверждает качество генерации или наличие загруженных моделей. При неготовности: 503/dependencies_unavailable с общим healthStatus.";
    }

    private void DescribePagination(OpenApiOperation operation, Type pageType)
    {
        foreach (var parameter in operation.Parameters!.OfType<OpenApiParameter>().Where(parameter => parameter.In == ParameterLocation.Query))
        {
            parameter.Name = System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(parameter.Name!);
            switch (parameter.Name?.ToLowerInvariant())
            {
                case "limit":
                    parameter.Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = pagination.MaxPageSize.ToString(CultureInfo.InvariantCulture), Default = JsonValue.Create(pagination.DefaultPageSize) };
                    parameter.Description = "Размер страницы. Границы и значение по умолчанию взяты из настроек этого экземпляра API.";
                    break;
                case "offset":
                    parameter.Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "0", Maximum = int.MaxValue.ToString(CultureInfo.InvariantCulture), Default = JsonValue.Create(0) };
                    parameter.Description = "Число пропускаемых записей; offset + фактический limit не превышает Int32.MaxValue. Список не является снимком данных.";
                    break;
                case "beforemessageid":
                    parameter.Schema = ApiSchemaTransformer.MessageIdSchema();
                    parameter.Description = "Необязательная исключающая граница истории: положительный Int64 строкой без ведущих нулей. Используйте X-Next-Cursor предыдущей страницы.";
                    break;
            }
        }

        var headers = operation.Responses!["200"].Headers!;
        headers["X-Page-Limit"] = Header("Фактический размер страницы.", new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = pagination.MaxPageSize.ToString(CultureInfo.InvariantCulture) });
        headers["X-Has-More"] = Header("Есть следующая страница (true/false).", new OpenApiSchema { Type = JsonSchemaType.Boolean });
        var cursor = pageType == typeof(MessagePageRequest);
        headers[cursor ? "X-Next-Cursor" : "X-Next-Offset"] = Header("Только при X-Has-More=true; передайте в следующий запрос.",
            cursor ? ApiSchemaTransformer.MessageIdSchema() : new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "0" });
        operation.Description += cursor
            ? " История выбирается по убыванию ID, выдаётся по возрастанию ID внутри страницы."
            : operation.OperationId?.StartsWith("Documents_", StringComparison.Ordinal) == true ? " Документы: id ASC; права фильтруются до пагинации."
            : operation.OperationId?.StartsWith("Agents_", StringComparison.Ordinal) == true ? " Агенты: id ASC; текущие права и активность последней версии фильтруются до пагинации."
            : " Пользователи: createdAtUtc ASC, id ASC; диалоги: updatedAtUtc DESC, id ASC.";
        operation.Description += " Тело — массив без обёртки и totalCount. Пустые и повторные параметры пагинации отклоняются с 400/validation_failed.";
    }

    private static OpenApiHeader Header(string description, OpenApiSchema schema) => new() { Description = description, Schema = schema };

    private static OpenApiSchema StreamEvent(string type, string property, IOpenApiSchema schema) => new()
    {
        Type = JsonSchemaType.Object,
        Required = new HashSet<string> { "type", property },
        Properties = new Dictionary<string, IOpenApiSchema>
        {
            ["type"] = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [JsonValue.Create(type)!] },
            [property] = schema
        }
    };

    private static string ErrorDescription(int status) => status switch
    {
        400 => "Ошибочный JSON/параметры (invalid_request, validation_failed), CSRF (invalid_csrf_token) или отсутствие документов (no_readable_documents для запросов к модели).",
        401 => "Нужна действующая сессия (authentication_required) или неверные учётные данные (invalid_credentials для login).",
        403 => "Недостаточно прав (access_denied); для защищённых API и /api/auth/* также возвращается при HTTP и AUTH_REQUIRE_HTTPS=true; удаление своего аккаунта запрещено (own_account_deletion_forbidden).",
        404 => "Ресурс не найден или недоступен пользователю: not_found; прежние маршруты диалогов/аккаунтов используют chat_not_found / user_not_found.",
        409 => "Конфликт: username_already_exists / last_administrator.",
        413 => "Слишком большой запрос: request_too_large, если отклонение обработано HTTP-конвейером приложения.",
        415 => "Неподдерживаемый Content-Type: unsupported_media_type.",
        429 => "Лимит попыток входа: rate_limit_exceeded.",
        501 => "Маршрут зарегистрирован, бизнес-логика не реализована и режим фикстур выключен: not_implemented.",
        503 => "Хранилище, зависимости или генерация недоступны: service_unavailable / dependencies_unavailable / chat_generation_failed / query_failed.",
        _ => "Необработанная ошибка: internal_error. Stack trace и значения настроек клиенту не передаются."
    };
}
