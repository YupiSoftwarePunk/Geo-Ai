# BE-02: DTO и каталог HTTP-контракта

Каталог DTO действующего и планируемого API. Общий HTTP-конверт ошибок реализован и описан в [Errors/README.md](Errors/README.md). Действующие операции публикуются в `GET /openapi/v1.json`; [экспорт схемы и границы публикации](../../doc-reader/OpenApi/README.md). [HTTP-фикстуры и передаваемый комплект](../../doc-reader.Tests/Fixtures/HTTP/README.md) содержат действующие примеры и отдельный [планируемый HTTP-контракт](../../doc-reader/OpenApi/PlannedApi.md) будущих операций.
Основание: «ТЗ ИИ11.docx», версия 1.0, разделы 2, 7, 16; описание агентов и документов уточняется разделами 4–6 и 9 того же ТЗ. Документ использован как источник требований, а объём изменения задан карточкой BE-02.

## Порядок BE-02

1. DTO и каталог действующих/будущих операций — реализованы.
2. Идентификаторы, пагинация, валидация и общий HTTP-контракт ошибок 400/401/403/404/409/503; охват также существующих 429/500.
3. Публикация OpenAPI, HTTP-фикстуры успехов/отказов, решение о выдаче ответа чата и проверка соответствия схем реальным маршрутам.

После каждого шага — ревью и коммит пользователя. Полная карточка не считается закрытой после одного шага.

## Действующий API

Типы в `doc_reader.Application.DTO.*` используются существующими endpoint. JSON имеет camelCase. DTO лежат в папках Accounts, Chats, Agents, Documents, Jobs, Administration и Processing. Интерфейсы сервисных зависимостей лежат отдельно в Application/Contracts.

Дополнение BE-06: QueryResponse/ChatMessageResponse содержат documentLinks (по умолчанию []). DocumentLinkResponse: documentId, fileName, downloadUrl. Application выдаёт проверенные ID/имена; API.Filters.DocumentLinksFilter создаёт обязательный относительный URL через LinkGenerator. sources остаётся массивом отображаемых имён без каталогов; сопоставление по имени/индексу запрещено. Ссылки истории включают унаследованные зависимости, а не только новые цитаты. Подробный пример и ограничения — [справочник API](../../doc-reader/OpenApi/Api.md).

| Метод и путь | Запрос | Успешный ответ |
|---|---|---|
| GET `/api/auth/csrf` | — | 200 `CsrfTokenResponse` |
| POST `/api/auth/login` | `LoginRequest` | 200 `UserResponse` + session cookie |
| GET `/api/auth/me` | — | 200 `UserResponse` |
| POST `/api/auth/logout` | — | 204, без тела |
| GET `/api/users` | `ListPageRequest`: offset, limit | 200 массив `UserResponse` |
| POST `/api/users` | `CreateUserRequest` | 201 `UserResponse` |
| DELETE `/api/users/{userId}` | — | 204, без тела |
| GET `/api/users/{userId}/chats` | `ListPageRequest`: offset, limit | 200 массив `ChatSummaryResponse` |
| GET `/api/users/{userId}/chats/{chatId}/messages` | `MessagePageRequest`: beforeMessageId, limit | 200 массив `ChatMessageResponse` |
| POST `/api/chats` | `CreateChatRequest` | 201 `ChatSummaryResponse` |
| GET `/api/chats` | `ListPageRequest`: offset, limit | 200 массив `ChatSummaryResponse` |
| GET `/api/chats/{chatId}` | — | 200 `ChatDetailResponse` |
| GET `/api/chats/{chatId}/messages` | `MessagePageRequest`: beforeMessageId, limit | 200 массив `ChatMessageResponse` |
| POST `/api/chats/{chatId}/messages` | `SendChatMessageRequest` | 200 `ChatMessageResponse` ассистента |
| DELETE `/api/chats/{chatId}` | — | 204, без тела |
| POST `/query` | `QueryRequest` | 200 `QueryResponse` |

`/api/users/**` требует текущую роль `admin`. Доступ к своим чатам проверяет сервер; вход и CSRF доступны анонимно. Остальные перечисленные операции требуют сессии. Запросы изменения состояния требуют CSRF. Технические `/`, `/health/live`, `/health/ready` описаны в существующей инструкции backend и не являются DTO предметных сущностей этой подзадачи.

### Семантика существующих DTO

| DTO | Поля и назначение |
|---|---|
| `LoginRequest` | username, password; действующие ограничения остаются в C#-атрибутах |
| `CreateUserRequest` | username, password, role; роли `user`, `department_head`, `knowledge_admin`, `admin`, `auditor`; default `user` |
| `UserResponse` | id, username, role, createdAtUtc; пароль/хэш отсутствуют |
| `CsrfTokenResponse` | token; выделен из анонимного объекта с сохранением JSON `{ "token": ... }`; тип допускает null по сигнатуре ASP.NET |
| `CreateChatRequest` | необязательный title; идентификатор и время назначает сервер |
| `ChatDetailResponse` | id, title, createdAtUtc, updatedAtUtc |
| `ChatSummaryResponse` | те же поля и messageCount |
| `SendChatMessageRequest` | prompt; useDocuments по умолчанию true; contextTokens необязателен и допускает null |
| `ChatMessageResponse` | id, role, content, createdAtUtc, usedDocuments, documentsSearched, sources, status, error |
| `QueryRequest` | prompt и useDocuments по умолчанию true; запрос не создаёт диалог |
| QueryResponse | answer, usedDocuments, documentsSearched, sources |
| ApiErrorResponse | type, title, status, code, requestId и опциональные errors/supportedExtensions/healthStatus/results; [каталог кодов](Errors/README.md) |

Роли сообщений: `user`, `assistant`; статусы: `pending`, `completed`, `failed`. `error` — текущая nullable строка ошибки сохранённого сообщения, а не общий HTTP-конверт ошибок. `sources` сейчас массив имён файлов; это не URI и не структурированные цитаты. `documentsSearched` сейчас означает число прочитанных документов корпуса, а не число найденных фрагментов.

Пользователи и чаты имеют UUID (`Guid`), сообщения — `Int64` в БД и десятичная строка в JSON. Даты формируются сервером в UTC. ID сообщения выдаётся десятичной строкой для точности JavaScript. Правила ID и страниц — в [Pagination/README.md](Pagination/README.md). Текущие сообщения передаются одним HTTP-ответом после генерации; streaming/SSE в этой подзадаче не добавляется.

`contextTokens`, если задан, сейчас ограничен 1024–4096. Отсутствие/null использует настройку `OLLAMA_CONTEXT_LENGTH`. Размер контекста, размер HTTP-страницы и размер текстового фрагмента — разные параметры. Новые значения лимитов в этом шаге не назначаются.

## Проект будущего контракта

DTO используются реализованными операциями и оставшимися заглушками. CRUD/версии агентов, каталог, создание/чтение диалогов и отправка сообщений подключены к реальным сценариям. Фактические схемы — `/openapi/v1.json` и `/openapi/fixtures.json`; статус каждой операции указан в [справочнике API](../../doc-reader/OpenApi/Api.md). Синтетические HTTP-примеры хранятся в `doc-reader/Fixtures`. Исходный planned-openapi.v1.json остаётся базовым контрактом BE-02.

### Агенты и диалоги

| Операция/данные | Проект DTO |
|---|---|
| Доступный пользователю агент | `AgentResponse` — id, name, description, status |
| Просмотр настроек администратором | `AgentConfigurationResponse` |
| Создание/изменение настроек | `SaveAgentRequest` |
| Выбор агента при создании диалога | `CreateAgentChatRequest` → `AgentChatResponse` |
| Переименование диалога | `RenameChatRequest` |
| Отправка сообщения агенту | `SendAgentMessageRequest` — prompt/useDocuments; настройки берутся из закреплённой версии |
| Метаданные источника в будущем контракте сообщений | `DocumentCitation` |

Статусы агента: `draft`, `active`, `disabled`. Обычный пользователь должен получать только разрешённых активных агентов. Системные инструкции и административные настройки доступны отдельной административной модели.

Настройки включают системные инструкции и их версию, модель и nullable параметры, ID источников знаний, разрешённые инструменты, доступ пользователей/групп, формат ответа, автора и время изменения. Автор, версия инструкций, ID и даты назначаются сервером и отсутствуют в `SaveAgentRequest`. InstructionsVersion — номер конфигурации строкой. Контекст и число выходных токенов при наличии положительны, температура конечна и неотрицательна; новых defaults нет. Агентские сообщения исполняют закреплённую конфигурацию; инструменты не запускаются, формат ответа передаётся как инструкция без гарантии structured output. ContextTokens из обычного SendChatMessageRequest не применяется к агентскому запросу.

`AccessPolicy.UserIds` и `GroupIds` — ссылки на внутренние сущности платформы. Они не являются AD SID и не означают реализацию AD. `KnowledgeSourceIds` — ссылки на зарегистрированные источники знаний, а не имена коллекций Qdrant. Метаданные источников управляются через /api/admin/knowledge-sources; обработка материалов остаётся отдельной задачей.

`DocumentCitation` содержит documentId, fileName, nullable version/modifiedAtUtc/pageNumber/section. Недоступные метаданные остаются null: страницы и версии нельзя выдумывать. Присоединение структурированных цитат к сообщению требует явного решения по версии контракта; существующий string[] sources не изменяется этим проектом.

### Документы и задания

| Операция/данные | Проект DTO |
|---|---|
| Просмотр документа | `DocumentResponse` |
| Административный просмотр с доступами | `DocumentAdministrationResponse` |
| Регистрация существующего файла | `RegisterDocumentRequest` |
| Включение/отключение поиска по документу | `SetDocumentEnabledRequest` |
| Изменение доступов документа | `SetDocumentAccessRequest` |
| Состояние обработки | `ProcessingJobResponse` |
| Повтор обработки | `RetryProcessingJobRequest` |

`DocumentResponse` содержит ID, имя файла, непрозрачный sourceFileId, MIME-тип, размер **в байтах** (Int64), дату изменения, владельца, nullable версию, хэш содержимого, isEnabled, статус, nullable lastJobId, warnings и nullable failure. Абсолютный путь NAS и credentials хранилища не передаются. `sourceFileId` должен разрешаться сервером в разрешённый файл; он не является произвольным путём с клиента или готовой download-ссылкой. Формат/алгоритм contentHash требует согласования при реализации регистрации.

Регистрация описывает метаданные. Протокол загрузки бинарного файла, выдача оригинала и удаление исходника не объявлены реализованными. Отключение документа в индексе не означает удаление оригинала.

Общие статусы обработки: `queued`, `processing`, `succeeded`, `succeeded_with_warnings`, `failed`. Статус документа описывает его обработку; статус задания — конкретную попытку. `ProcessingJobResponse` содержит ID задания/документа, kind, status, attempt, createdAtUtc и nullable startedAtUtc/finishedAtUtc, warnings/failure. Предлагается считать попытки с 1; численный предел повторов не задан и требует настройки/согласования.

Сейчас проектируется только вид задания `document_indexing`. OCR, AD и дополнительные агенты не добавляются. Статусы сериализуются строками; числовые и неизвестные значения отклоняются сериализатором. `ProcessingIssue` — code/message результата фоновой обработки, а не HTTP-ошибка; реальные коды обработки должны определяться карточкой обработки документов. Коды `fixture_*` в примерах исключительно синтетические.

### Администрирование

Существующие создание/просмотр/удаление пользователей и просмотр их чатов остаются на `CreateUserRequest`, `UserResponse`, `ChatSummaryResponse`, `ChatMessageResponse`.

Проектируются `RoleResponse`, `SetUserRoleRequest` и `AuditEventResponse`. Пять ролей раздела 7 ТЗ сохранены в БД и принимаются при создании пользователя. [Матрица разрешений](../Authorization/README.md) защищает действующие операции; PUT /api/admin/users/{userId}/role уже меняет роль и отзывает прежние сессии; четыре PUT /access уже сохраняют назначения, возвращая AccessPolicy. Чтение HTTP-аудита пока остаётся фикстурой. Роль admin не предоставляет права читать чужую историю. Событие аудита содержит ID, nullable actorUserId, action, entityType/entityId, occurredAtUtc, nullable requestId; полные prompts, пароли и документы в эту модель не включены. Справочники action/entityType утверждаются вместе с аудитом.

## Примеры и проверки

- `doc-reader.Tests/Fixtures/DTO/current-api.json` — примеры JSON действующих DTO.
- `doc-reader.Tests/Fixtures/DTO/planned-api.json` — проектные примеры будущих DTO; не ответы существующего API.
- `DtoSerializationTests` проверяет читаемость примеров и сохранение JSON-полей/типов при сериализации, строковые состояния и состав публичных моделей.
- Существующие HTTP-регрессии продолжают проверять реальные чат-контроллеры. Обычный smoke-тест проверяет также выделенный `CsrfTokenResponse` через настоящий endpoint.

Примеры в Fixtures/DTO описывают только payload. HTTP-комплект содержит 19 бизнес-реализованных операций, базовый snapshot 26 операций BE-02 и схему всех 51 зарегистрированных заглушек. Статусы implemented/planned/fixture различают бизнес-готовность и возможность получить синтетический HTTP-ответ.

Проверки:

```powershell
dotnet test doc-reader.slnx --no-restore --nologo
dotnet format doc-reader.slnx --no-restore --verify-no-changes --severity warn --verbosity minimal
pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-health.ps1
```

Фактические результаты — в `doc-reader.Tests/README.md`. Чек-лист карточки не изменяется автоматически.

### Источники знаний

KnowledgeSourceResponse содержит id, name, description, isEnabled и access. SaveKnowledgeSourceRequest создаёт источник с явными назначениями пользователей/групп; UpdateKnowledgeSourceRequest меняет только name, description и isEnabled. Имя непустое, description может быть пустой строкой, isEnabled обязателен в JSON. Изменение access выполняется отдельным SetKnowledgeSourceAccessRequest; лишнее поле access при обновлении метаданных не меняет назначения.

### HTTP заданий обработки

ProcessingJobResponse используется реальными GET /api/jobs и /api/jobs/{jobId}, POST /api/admin/jobs и /api/admin/jobs/retry. CreateProcessingJobRequest содержит documentId и необязательный nullable knowledgeSourceId (непустой UUID при указании). Без явного источника постановка разрешена только при одном доступном включённом источнике документа; неоднозначность даёт 409. RetryProcessingJobRequest содержит jobId последней failed-попытки. Возвращаются новый ID и queued с Location, без обещания автоматического исполнения.

Автор, attempt, даты, внутренний claimToken, хэши и состояние не задаются клиентом. DTO не выдаёт claimToken, путь, фрагменты и provider exception; коды предупреждений/ошибок общие с каталогом документов через ProcessingResultMapper. Доступ к статусу ограничен ролью управляющего и текущим назначением источника/связью документа, независимо от читательского ACL. Фоновый worker и HTTP refresh документа остаются отдельной работой.

### Административные каталоги групп и ролей

GroupResponse и SaveGroupRequest используются реальными CRUD групп; вход содержит только name. Создание не задаёт членство, обновление не меняет его. SetGroupMembersRequest остаётся отдельной командой. RoleResponse возвращается из PostgreSQL через GET /api/admin/roles с общими limit/offset; endpoint не позволяет изменить роль пользователя или справочник. Все операции доступны только admin, ошибки неизвестной группы — 404; удаление назначенной группы — 409. Примеры и ограничения — в справочнике API.
