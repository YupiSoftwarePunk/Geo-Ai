# BE-02: планируемый HTTP-контракт v1

Это исторический baseline для контрактных тестов. Роли, членство и HTTP-команды ACL уже подключены; для них актуален `/openapi/v1.json`. У операций ACL документа и аудита реальный успешный ответ — AccessPolicy, прежние planned-примеры не являются текущим контрактом. Сверяйтесь с [Api.md](Api.md) по статусу каждой операции.

**Бизнес-логика операций ниже имеет статус planned / not-implemented.** Маршруты зарегистрированы контроллерами-заглушками. При `API_FIXTURES_ENABLED=true` backend выдаёт синтетические HTTP-фикстуры, иначе возвращает 501/not_implemented. Полный актуальный список маршрутов и тела запросов — в [Api.md](Api.md).

Исходный контракт BE-02: `doc-reader.Tests/Fixtures/HTTP/planned-openapi.v1.json`; прежние 219 примеров теперь хранятся в `doc-reader/Fixtures/planned-api.json` и используются сервером и тестами из одного файла. Дополнительные примеры — `doc-reader/Fixtures/management-api.json`. Фактически зарегистрированные заглушки публикуются в `/openapi/fixtures.json`.

`/openapi/v1.json` содержит только бизнес-реализованные операции. `/openapi/fixtures.json` содержит заглушки с `x-implementation: fixture`; это отдельная схема, не заявление о готовности бизнес-логики. Старый snapshot planned-openapi.v1.json сохраняет статус planned и служит базовым контрактом BE-02.

## Общие правила

- Все операции требуют действующую cookie `doc-reader.session`. Admin в исходном snapshot обозначает административную операцию; актуальные роли уточнены в [Api.md](Api.md) и /openapi/fixtures.json, в том числе knowledge_admin для назначенных источников и auditor для аудита. POST/PUT/PATCH/DELETE требуют одновременно CSRF-header и CSRF-cookie.
- Path ID и ссылки на сущности — непустые UUID; ID сообщений и курсор — положительный Int64 строкой. Некорректное значение — 400, отсутствующий/недоступный ресурс — 404. Имена файлов в sources не становятся ID документов или структурированными цитатами.
- Для запросов обязательны не имеющие default non-nullable поля DTO. Nullable/default поля можно опустить. Это требование будущего HTTP-обработчика: при реализации он должен проверять присутствие обязательных полей, в том числе bool/UUID, а не подставлять CLR default. Существующие StringLength/Required/Range DTO сохраняются; произвольные численные ограничения моделей не назначаются.
- Списки — массивы, параметры limit/offset; offset=0 при отсутствии, limit по API_DEFAULT_PAGE_SIZE, максимум API_MAX_PAGE_SIZE. offset + фактический limit не превышает Int32.MaxValue. Пустые, повторные и недопустимые параметры — 400. Ответ: X-Page-Limit, X-Has-More; X-Next-Offset только при наличии следующей страницы. TotalCount и снимок данных не обещаются.
- История сообщений использует limit/beforeMessageId и X-Next-Cursor. Граница исключающая; выборка с конца, выдача по возрастанию ID внутри страницы. Курсор сохраняется строкой. Пустая страница — 200 с [], а не 404.
- Создание объекта — 201 и Location. Принятие повтора задания — 202 и Location, это ещё не успешная обработка. Удаление — 204 без тела.
- Ошибки — существующий ApiErrorResponse, application/problem+json, стабильный code и requestId=X-Request-ID; без stack trace, detail, exception, prompts и секретов. Для будущих маршрутов численные SLA, интервалы polling, размеры файлов, страницы, сроки хранения и пределы повторов не заданы.

## Операции

| Метод и путь | Запрос | Успех | Доступ |
|---|---|---|---|
| GET `/api/agents` | limit/offset | 200 AgentResponse[] | User |
| GET `/api/agents/{agentId}` | — | 200 AgentResponse | User |
| GET `/api/admin/agents` | limit/offset | 200 AgentConfigurationResponse[] | Admin |
| POST `/api/admin/agents` | SaveAgentRequest | 201 AgentConfigurationResponse | Admin |
| GET `/api/admin/agents/{agentId}` | — | 200 AgentConfigurationResponse | Admin |
| PUT `/api/admin/agents/{agentId}` | SaveAgentRequest | 200 AgentConfigurationResponse | Admin |
| GET `/api/agent-chats` | limit/offset | 200 AgentChatResponse[] | User |
| POST `/api/agent-chats` | CreateAgentChatRequest | 201 AgentChatResponse | User |
| GET `/api/agent-chats/{chatId}` | — | 200 AgentChatResponse | Owner |
| PATCH `/api/agent-chats/{chatId}` | RenameChatRequest | 200 AgentChatResponse | Owner |
| DELETE `/api/agent-chats/{chatId}` | — | 204 | Owner |
| GET `/api/agent-chats/{chatId}/messages` | limit/beforeMessageId | 200 ChatMessageResponse[] | Owner |
| POST `/api/agent-chats/{chatId}/messages` | SendChatMessageRequest | 200 ChatMessageResponse | Owner |
| GET `/api/documents` | limit/offset | 200 DocumentResponse[] | User |
| GET `/api/documents/{documentId}` | — | 200 DocumentResponse | User |
| GET `/api/admin/documents` | limit/offset | 200 DocumentAdministrationResponse[] | Admin |
| POST `/api/admin/documents` | RegisterDocumentRequest | 201 DocumentAdministrationResponse | Admin |
| GET `/api/admin/documents/{documentId}` | — | 200 DocumentAdministrationResponse | Admin |
| PUT `/api/admin/documents/{documentId}/enabled` | SetDocumentEnabledRequest | 200 DocumentAdministrationResponse | Admin |
| PUT `/api/admin/documents/{documentId}/access` | SetDocumentAccessRequest | 200 DocumentAdministrationResponse | Admin |
| GET `/api/jobs` | limit/offset | 200 ProcessingJobResponse[] | User |
| GET `/api/jobs/{jobId}` | — | 200 ProcessingJobResponse | User |
| POST `/api/admin/jobs/retry` | RetryProcessingJobRequest | 202 ProcessingJobResponse | Admin |
| GET `/api/admin/roles` | limit/offset | 200 RoleResponse[] | Admin |
| PUT `/api/admin/users/{userId}/role` | SetUserRoleRequest | 200 UserResponse | Admin |
| GET `/api/admin/audit-events` | limit/offset | 200 AuditEventResponse[] | Admin |

User означает действующую сессию и проверку доступа к ресурсу; это не доступ ко всем объектам платформы. Owner — только собственный диалог. Документы/задания фильтруются по разрешённым документам; чужие объекты скрываются через 404. Публичный список агентов содержит только разрешённые active; административный — также draft/disabled. Системные инструкции и AccessPolicy не включаются в публичный AgentResponse.

Уточнение столбца Admin по таблице ролей ТЗ: административные операции с документами и retry разрешены также knowledge_admin только для назначенных источников; аудит — auditor только в назначенной области. Остальные административные операции требуют admin. User/Owner требуют пользовательской возможности; auditor её не получает. Возможность роли и назначение ресурса проверяются отдельно.

Порядок списков: агенты — name ASC/id ASC; диалоги — updatedAtUtc DESC/id ASC; документы — fileName ASC/id ASC; задания — createdAtUtc DESC/id ASC; роли — id ASC; аудит — occurredAtUtc DESC/id ASC. После нормализации/получения страницы потребитель не должен вычислять следующий offset/cursor по своим предположениям: он берётся из заголовков.

## Решения для ревью

1. **Диалоги с агентом имеют отдельный ресурс `/api/agent-chats`.** Действующий CreateChatRequest и `/api/chats` остаются совместимыми. agentId передаётся один раз в теле создания; после создания смена агента не предусмотрена. Неактивный/недоступный агент — 404 agent_not_found. История и отправка используют текущий ChatMessageResponse; один полный JSON после генерации, без SSE/202. Успех — сохранённый assistant completed, при 503 chat_generation_failed в истории остаётся failed.
2. **Изменение конфигурации агента — полный PUT.** SaveAgentRequest не принимает ID, автора, время и версию инструкций: они назначаются сервером. Уникальность name, численные границы inference и дополнительных инструментов этим контрактом не вводятся.
3. **Регистрация документа — метаданные существующего sourceFileId.** Бинарный upload не определяется. 201 означает созданную запись с status=queued и lastJobId, а не готовность RAG. Повтор зарегистрированного sourceFileId — 409 document_already_registered; неизвестный sourceFileId — 404 source_file_not_found. Изменение AccessPolicy — полная замена. Выключение isEnabled исключает документ из поиска, не удаляет запись и не снимает доступы.
4. **Повтор обработки создаёт новое задание.** POST принимает jobId, допустим только failed. Ответ 202: новый ID, тот же documentId, queued, attempt=предыдущее+1, Location `/api/jobs/{newId}`. Иное состояние — 409 job_not_retryable. Исходное задание и его результат сохраняются. Опрос — GET Location; конкретный интервал и дедлайн не назначаются.
5. **Роли соответствуют таблице раздела 7 ТЗ:** user, department_head, knowledge_admin, admin, auditor. Оба администратора имеют также пользовательские возможности по решению Дениса. Собственные диалоги доступны первым четырём ролям; auditor не получает пользовательский чат. Управление пользователями/ролями, конфигурацией агентов и системы — только admin. Управление документами/индексацией — admin или knowledge_admin только для назначенных источников. Аудит — admin или auditor только в назначенной области. Роль не даёт автоматического чтения чужого содержимого. PUT роли использует roleId из справочника; неизвестная роль — 404 role_not_found, понижение последнего admin — 409 last_administrator; сессии изменённого пользователя отзываются, изменение журналируется. Эти операции пока planned. userIds/groupIds — внутренние UUID, не AD SID.
6. **Аудит имеет непрозрачные action/entityType.** Это строки, а не закрытый enum. Значения fixture.* в примерах синтетические. Полные prompts, файлы, пароли и хэши не включаются. OCR, AD и дополнительные агенты не реализуются этим изменением.

## Ошибки

В каждой операции указаны только применимые статусы. Общие: 400 validation_failed/invalid_request/invalid_csrf_token, 401 authentication_required, 403 access_denied, 500 internal_error, 503 service_unavailable; JSON-тела — 415 unsupported_media_type. Для отправки сообщения 400 также no_readable_documents, 503 — chat_generation_failed.

Ресурсные 404: agent_not_found, chat_not_found, document_not_found, source_file_not_found, job_not_found, user_not_found, role_not_found. Конфликты 409: document_already_registered, job_not_retryable, last_administrator. Новые коды зафиксированы в планируемом документе; production-каталог и обработчики будут добавлены вместе с реализацией маршрутов.

## Доказательство независимого потребления

PlannedHttpContractTests проверяет все 26 операций и 219 синтетических сценариев по OpenAPI, сериализацию успешных тел в соответствующие C# DTO, обязательные/nullable поля и строковые enum/ID. HTTP-транспорт в тесте обслуживает только выбранную фикстуру: сверяет method/path/headers/body, возвращает status/headers/body без доступа к настоящим endpoint, БД или моделям.

Отдельно проверены цепочки выбора агента → создания диалога → полного ответа → истории и failed-задания → повтора → перехода по Location к новому queued-заданию. Проверяется, что планируемых путей нет среди зарегистрированных маршрутов и в действующем OpenAPI. Потребитель может использовать те же JSON-файлы для своего mock-адаптера; frontend-код в этом репозитории не меняется.

Команды получения комплекта и явного обновления снимков — в [инструкции HTTP-фикстур](../../doc-reader.Tests/Fixtures/HTTP/README.md). При реализации endpoint необходимо перенести его описание/примеры из planned в implemented, добавить фактические HTTP-регрессии и обновить manifest. До этого ответы планируемых операций доказываются только схемой и mock-транспортом, не работающим API.
