# HTTP API: зарегистрированные маршруты

84 операции: 78 с бизнес-логикой и 6 заглушек. Статус указан в таблицах. Backend-карточки BE-01–BE-09 сверены на доступной доске Kaiten; поиск других BE-карточек их не показал. Остальные маршруты конкретизируют функции ТЗ v1.0, §§3–9. ТЗ не задаёт готовые URL. OCR, AD, дополнительные специализированные агенты и автоматические действия во внешних системах остаются отдельной очередью.

[Приёмка объектной авторизации BE-06](../../doc-reader.Application/Authorization/ObjectAuthorizationAcceptance.md): проверенные каналы, тесты и разграничение готовой авторизации и будущей функциональности. Готовый фикстурный контракт не подтверждает выполнение операции над реальным ресурсом.

## Подключение

Базовый адрес — адрес вашего backend; в локальном Compose это обычно https://localhost:3443 через сайт или http://localhost:5080 напрямую. Учитывайте AUTH_REQUIRE_HTTPS: для реального входа используйте согласованный HTTPS-адрес.

При AUTH_REQUIRE_HTTPS=true все защищённые операции и четыре /api/auth/* операции по HTTP возвращают 403/access_denied до чтения credentials и проверки cookie, включая режим фикстур. Перенаправления нет; cookie и сессия не создаются. Корень сервиса, health и схемы /openapi/*.json остаются доступны по HTTP. X-Forwarded-Proto учитывается только от явно настроенных TRUSTED_PROXY_NETWORKS, совместно с X-Forwarded-For и для одного ближайшего proxy. Не задавайте сети клиентов как доверенные proxy. Пустой список из разделителей и некорректные CIDR отклоняются при запуске без вывода значений.

- GET /api/auth/csrf выдаёт token и cookie; POST /api/auth/login принимает логин/пароль. После входа получите новый CSRF-token.
- Отправляйте настоящую сессионную cookie (в браузере credentials: include). POST/PUT/PATCH/DELETE требуют X-CSRF-TOKEN и соответствующую cookie. Значения токенов из JSON-фикстур для входа не подходят.
- JSON-тело: Content-Type: application/json. UUID не пустые; ID сообщений и курсор — строки. head в таблице означает роль department_head.
- Списки: limit/offset; история сообщений: limit/beforeMessageId. Читайте X-Page-Limit, X-Has-More, X-Next-Offset или X-Next-Cursor.
- Ошибка: application/problem+json с code и requestId, совпадающим с X-Request-ID. Неизвестный путь — 404/not_found после проверок сессии/CSRF.
- Оба чата возвращают один полный JSON; streaming/SSE не используется.

## Режим фикстур

API_FIXTURES_ENABLED=false по умолчанию: заглушка отвечает 501/not_implemented после авторизации и валидации. Для разработки потребителя включите true в окружении backend. В Compose параметр передаётся только сервису app:

```powershell
$env:API_FIXTURES_ENABLED = 'true'
docker compose up -d --build --no-deps app
```

Для dotnet run задайте ту же переменную в окружении процесса. Чтобы выключить режим, установите false и перезапустите backend; для Compose пересоздайте app. Изменение .env само по себе не меняет уже работающий процесс.

В режиме фикстур возвращается X-API-Implementation: fixture. По умолчанию выбирается сценарий OperationId.success. Заголовок X-Fixture-Scenario выбирает конкретный сценарий этой операции, например AdminSettings_Get.success; чужой/неизвестный ID — 400. Имена и примеры запросов находятся в Fixtures/planned-api.json и Fixtures/management-api.json. Из 247 сохранённых сценариев 23 относятся к оставшимся заглушкам; прежние примеры ролей и членства сохранены как данные контракта.

Фикстуры статические: изменения не сохраняются, задания не выполняются, очередь и зависимости не опрашиваются. Переход по offset/cursor выбирает сохранённую следующую/пустую страницу; это не выборка данных. Ответы используют фиксированные синтетические UUID; берите ID из ответов/примеров, не ожидайте отражения произвольного ID из URL. Cookies не воспроизводятся, requestId ошибок формируется для текущего запроса. Роли, вход, CSRF и ограничения формата запросов проверяются настоящим конвейером; назначения отдельных объектов фикстурами не моделируются. 76 реализованных операций работают с бизнес-логикой.

## Схемы

- GET /openapi/v1.json — реализованные операции.
- GET /openapi/fixtures.json — зарегистрированные заглушки с x-implementation: fixture, DTO, заголовками и ошибками, включая 501.
- planned-openapi.v1.json в тестовом комплекте — исходный контракт 26 операций BE-02; статус planned относится к бизнес-логике.
- Артефакт CI backend-http-contract-v1 содержит обе схемы, примеры и этот справочник.

В таблицах приведены JSON-примеры, а не реальные учётные данные. Точная обязательность/nullable-поля — в OpenAPI. null в настройках означает отсутствие согласованного/заданного значения; новые численные лимиты и SLA не назначены.

## Реализовано

| Метод | URL | JSON-тело | Успешный ответ |
|---|---|---|---|
| GET | `/api/auth/csrf` | — | 200 CsrfTokenResponse |
| POST | `/api/auth/login` | `{"username":"<username>","password":"<password>"}` | 200 UserResponse |
| GET | `/api/auth/me` | — | 200 UserResponse |
| GET | `/api/documents` | — | 200 DocumentResponse[], limit/offset |
| GET | `/api/documents/{documentId}` | — | 200 DocumentResponse |
| GET | `/api/documents/{documentId}/download` | — | 200 application/octet-stream, attachment |
| POST | `/api/admin/jobs/retry` | `{"jobId":"50000000-0000-0000-0000-000000000001"}` | 202 ProcessingJobResponse |
| POST | `/api/admin/jobs` | `{"documentId":"40000000-0000-0000-0000-000000000001"}` | 202 ProcessingJobResponse |
| GET | `/api/jobs` | — | 200 ProcessingJobResponse[] |
| GET | `/api/jobs/{jobId}` | — | 200 ProcessingJobResponse |
| GET | `/api/admin/audit-events` | — | 200 AuditEventResponse[] |
| GET | `/api/admin/audit-events/{eventId}` | — | 200 AuditEventResponse |
| GET | `/api/admin/groups` | — | 200 GroupResponse[] |
| POST | `/api/admin/groups` | `{"name":"Тестовая группа"}` | 201 GroupResponse |
| GET | `/api/admin/groups/{groupId}` | — | 200 GroupResponse |
| PUT | `/api/admin/groups/{groupId}` | `{"name":"Тестовая группа"}` | 200 GroupResponse |
| DELETE | `/api/admin/groups/{groupId}` | — | 204 без тела |
| GET | `/api/admin/roles` | — | 200 RoleResponse[] |
| GET | `/api/admin/knowledge-sources` | — | 200 KnowledgeSourceResponse[] |
| POST | `/api/admin/knowledge-sources` | `{"name":"Тестовый источник","description":"Синтетические данные, без подключения к NAS","isEnabled":true,"access":{"userIds":[],"groupIds":[]}}` | 201 KnowledgeSourceResponse |
| GET | `/api/admin/knowledge-sources/{sourceId}` | — | 200 KnowledgeSourceResponse |
| PUT | `/api/admin/knowledge-sources/{sourceId}` | `{"name":"Источник","description":"","isEnabled":false}` | 200 KnowledgeSourceResponse |
| DELETE | `/api/admin/knowledge-sources/{sourceId}` | — | 204 без тела |
| GET | `/api/admin/agents` | — | 200 AgentConfigurationResponse[] |
| POST | `/api/admin/agents` | `{"name":"Общий помощник","description":"Тестовый агент","status":"draft","systemInstructions":"Отвечай по разрешённым источникам.","model":{"model":"fixture-model","contextTokens":null,"temperature":null,"maxOutputTokens":null},"knowledgeSourceIds":[],"allowedTools":[],"access":{"userIds":["20000000-0000-0000-0000-000000000001"],"groupIds":[]},"responseFormat":"fixture-format-v1"}` | 201 AgentConfigurationResponse |
| GET | `/api/admin/agents/{agentId}` | — | 200 AgentConfigurationResponse |
| PUT | `/api/admin/agents/{agentId}` | `{"name":"Общий помощник","description":"Тестовый агент","status":"draft","systemInstructions":"Отвечай по разрешённым источникам.","model":{"model":"fixture-model","contextTokens":null,"temperature":null,"maxOutputTokens":null},"knowledgeSourceIds":[],"allowedTools":[],"access":{"userIds":["20000000-0000-0000-0000-000000000001"],"groupIds":[]},"responseFormat":"fixture-format-v1"}` | 200 AgentConfigurationResponse |
| DELETE | `/api/admin/agents/{agentId}` | — | 204 JSON |
| GET | `/api/admin/agents/{agentId}/versions` | — | 200 AgentVersionResponse[] |
| GET | `/api/admin/agents/{agentId}/versions/{versionId}` | — | 200 AgentVersionResponse |
| GET | `/api/agents` | — | 200 AgentResponse[], limit/offset |
| GET | `/api/agents/{agentId}` | — | 200 AgentResponse |
| POST | `/api/agent-chats` | `{"agentId":"30000000-0000-0000-0000-000000000001","title":"Диалог с агентом"}` | 201 AgentChatResponse + Location |
| GET | `/api/agent-chats` | — | 200 AgentChatResponse[], limit/offset |
| GET | `/api/agent-chats/{chatId}` | — | 200 AgentChatResponse |
| PATCH | `/api/agent-chats/{chatId}` | `{"title":"Новое название"}` | 200 AgentChatResponse |
| DELETE | `/api/agent-chats/{chatId}` | — | 204 без тела |
| GET | `/api/agent-chats/{chatId}/export` | — | 200 text/plain; UTF-8, attachment |
| POST | `/api/agent-chats/{chatId}/messages` | `{"prompt":"Привет","useDocuments":false}` | 200 ChatMessageResponse |
| GET | `/api/agent-chats/{chatId}/messages` | — | 200 ChatMessageResponse[], limit/beforeMessageId |
| POST | `/api/auth/logout` | — | 204 JSON |
| POST | `/api/chats` | `{"title":"Диалог из HTTP-фикстуры"}` | 201 ChatSummaryResponse |
| GET | `/api/chats` | — | 200 ChatSummaryResponse[] |
| GET | `/api/chats/{chatId}` | — | 200 ChatDetailResponse |
| PATCH | `/api/chats/{chatId}` | `{"title":"Новое название"}` | 200 ChatDetailResponse |
| DELETE | `/api/chats/{chatId}` | — | 204 JSON |
| GET | `/api/chats/{chatId}/messages` | — | 200 ChatMessageResponse[] |
| POST | `/api/chats/{chatId}/messages` | `{"prompt":"Привет","useDocuments":false,"contextTokens":1024}` | 200 ChatMessageResponse |
| GET | `/health/live` | — | 200 HealthResponse |
| GET | `/health/ready` | — | 200 HealthResponse |
| POST | `/query` | `{"prompt":"Привет","useDocuments":false}` | 200 QueryResponse |
| GET | `/` | — | 200 ServiceInfoResponse |
| GET | `/api/users` | — | 200 UserResponse[] |
| POST | `/api/users` | `{"username":"new-user","password":"<password-12-or-more-characters>","role":"user"}` | 201 UserResponse |
| GET | `/api/users/{userId}/chats` | — | 200 ChatSummaryResponse[] |
| GET | `/api/users/{userId}/chats/{chatId}/messages` | — | 200 ChatMessageResponse[] |
| DELETE | `/api/users/{userId}` | — | 204 JSON |

### Каталог документов

GET /api/documents и GET /api/documents/{documentId} работают с PostgreSQL независимо от API_FIXTURES_ENABLED и X-Fixture-Scenario. Нужны сессия и пользовательская возможность чтения; auditor получает 403. ACL/владение, включённость документа и границы подразделений фильтруются в БД до limit/offset. Порядок — id ASC; пустой список — 200 [], закрытый/отключённый/отсутствующий ID — одинаковый 404/not_found. Администратор не получает автоматического чтения.

DocumentResponse сохраняет поля контракта. sourceFileId — непрозрачный UUID документа, не путь NAS. fileName содержит только имя без каталогов; внутренние пути, ACL, текст фрагментов и credentials заданий не выдаются. fileName, mediaType, sizeBytes, modifiedAtUtc могут быть null, если метаданные ещё не получены. version остаётся null, пока отдельная версия документа не определена. status/lastJobId отражают последнее задание по createdAtUtc DESC, id DESC; без задания оба null. Это изменение nullable-схемы прежних фикстур. Предупреждения и ошибка обработки содержат стабильные коды и безопасные сообщения; технические исключения не публикуются. Данные каталога — сохранённые метаданные, чтение исходного файла здесь не выполняется.

GET /api/documents/{documentId}/download выдаёт исходные байты как application/octet-stream с Content-Disposition: attachment и безопасным именем файла, X-Content-Type-Options: nosniff и Cache-Control: no-store. Путь берётся только из зарегистрированной записи; параметра пути клиента нет. UUID сам по себе не даёт права; ACL/владение, роль, включённость и подразделения проверяются до и после чтения файла. Хэш снимка должен совпасть с зарегистрированным. Закрытый, отключённый, отсутствующий, удалённый или изменённый файл — 404/not_found без имени и внутренних путей; недоступное хранилище — 503/service_unavailable. После изменения содержимого требуется зарегистрированное обновление метаданных. Range и условная выдача/304 без повторной авторизации не включены; сохранённый URL всегда проходит новые проверки. Ответ не зависит от режима фикстур.

Скачивание не запускает извлечение текста и не выдаёт прямую ссылку NAS. Сейчас файл читается как снимок байтов в памяти; численные лимиты размера/параллельности не назначены, нагрузочная пригодность не подтверждается этим шагом.

### Источники ответа и ссылки из истории

Обычный чат и /query повторно проверяют сессию и текущую роль в процессе запроса; чат дополнительно проверяет владельца. Документы поиска и зависимости истории проверяются перед embedding/поиском, перед передачей контекста модели и после генерации. UseDocuments=false не отменяет проверку документных зависимостей прошлых сообщений. Уже закрытые сообщения исключаются из нового контекста; отзыв после формирования контекста прерывает запрос с 403/access_denied без ответа модели. При отзыве сессии в процессе также возвращается 403; новый запрос без действующей сессии — 401. Неудачный ответ чата сохраняется как failed без сгенерированного текста. Проверки — контрольные точки, а не отмена уже отправленных данных. Число операций и DTO этим изменением не меняются.

QueryResponse и ChatMessageResponse дополнены documentLinks. Поле присутствует в реальных ответах /query, отправки сообщения, /api/chats/{chatId}/messages и доступной владельцу истории /api/users/{userId}/chats/{chatId}/messages. Без зависимостей от документов — []. Пример полей ответа:

```json
{
  "sources": ["report.txt"],
  "documentLinks": [{
    "documentId": "40000000-0000-0000-0000-000000000001",
    "fileName": "report.txt",
    "downloadUrl": "/api/documents/40000000-0000-0000-0000-000000000001/download"
  }]
}
```

sources сохраняет тип string[], но теперь содержит только отображаемые имена без каталогов. Имена могут повторяться; не стройте URL из sources и не сопоставляйте массивы по имени/индексу. documentId — идентификатор, downloadUrl создаётся HTTP-слоем по зарегистрированному маршруту, с учётом PathBase. URL относителен backend: при разных origin разрешайте его относительно адреса backend, не добавляя PathBase повторно. Заголовок Host и свободный текст модели не задают адрес ссылки.

documentLinks перечисляет документы, от которых зависит содержимое/контекст, включая унаследованные зависимости продолжения диалога с useDocuments=false. Это не обещание, что каждый такой документ заново цитировался в текущем ответе. История восстанавливает ссылки по сохранённым MessageDocumentReference и актуально разрешённым метаданным одним запросом на страницу, без чтения исходных файлов. Непроверяемые старые источники и несоответствие сохранённого источника его документам закрывают чтение; при отзыве зависимого документа защищённая история возвращает 403/access_denied. Старый downloadUrl после отзыва — 404/not_found. Ссылка не содержит токена и не предоставляет дополнительных прав.

Скачивается текущий зарегистрированный файл; исторические копии исходников и ссылки на точные страницы этим изменением не создаются. Тексты прежних сообщений не переписываются. Страницы и версии источников не придумываются. Поля documentLinks и sources проверяются сервером; произвольная ссылка внутри текста ответа модели не становится проверенным источником.

### Доступные агенты и создание диалога

GET /api/agents и GET /api/agents/{agentId} читают PostgreSQL независимо от режима фикстур. Доступны user, department_head, knowledge_admin и admin по явному назначению; auditor получает 403. Учитывается только последняя версия агента: она должна быть активной. Более старая активная версия не используется, если последняя — draft/disabled. ACL, действующее членство в группах и границы руководителя проверяются до limit/offset; порядок — id ASC. Нет разрешённых агентов — 200 []; неизвестный, закрытый или неактивный агент — одинаковый 404/not_found. Ответ содержит только id/name/description/status, без системных инструкций, модели, инструментов, ACL и источников.

POST /api/agent-chats требует сессию, пользовательскую возможность работы с агентами и CSRF. Принимает только agentId и необязательный title (до 200 символов); пробелы нормализуются, пустое имя — существующее значение New chat. Владелец берётся из сессии, версия выбирается сервером. Назначение, роль, область и последняя активная версия проверяются при вставке в одном MVCC-снимке; диалог сохраняет AgentId/AgentVersionId в БД. Переданные лишние userId/agentVersionId не задают владельца или версию. Закрытый/неактивный/неизвестный агент — 404/not_found, без создания строки. Последующее изменение конфигурации не перепривязывает прежний диалог. Доступ к агенту не даёт чтения его документов.

201 означает сохранение настоящего диалога; Location указывает реальную карточку. Список, карточка, переименование, удаление, история и экспорт читают PostgreSQL независимо от API_FIXTURES_ENABLED. Для всех операций нужны владелец, актуальная роль, ACL агента и область руководителя. Список фильтруется до пагинации: updatedAtUtc DESC, id ASC. Чужой, недоступный, отсутствующий и обычный диалог через эти URL дают одинаковый 404/not_found. Auditor — 403. PATCH принимает только title (непустой, до 200 символов); лишние поля не меняют владельца или привязку. DELETE удаляет сообщения и ссылки вместе с диалогом.

История использует limit/beforeMessageId и строковые ID сообщений. История и экспорт повторно проверяют документы, provenance и доступ к агенту перед выдачей; отзыв документа или старая история без достоверных зависимостей — 403/access_denied без текста. Метаданные, переименование и удаление не читают документы. Отключение агента запрещает новые диалоги и генерацию, но оставляет архив владельцу с текущим назначением. Отзыв назначения агента закрывает также архив.

Экспорт — полный UTF-8 text/plain в attachment chat-{chatId}.txt, Cache-Control: no-store, nosniff. Содержит свои сообщения и защищённые относительные ссылки документов без путей хранилища. Все сообщения проверяются до начала ответа; экспорт формируется в памяти, новые численные лимиты не назначены. Сохранённая ссылка снова проверяет права при скачивании. Отправка сообщений по закреплённой версии подключена к реальной логике. Общая модель не вызывается вместо закреплённой конфигурации; для создания нужны существующие агент, активная версия и назначения. UUID из фикстуры не создаёт эти данные.

### Администрирование агентов и версии

Все /api/admin/agents операции работают с PostgreSQL независимо от режима фикстур и доступны только admin. Список — последние конфигурации всех статусов, id ASC, limit/offset. Карточка — последняя версия; versions — number DESC с limit/offset. GET конкретной версии проверяет одновременно agentId и versionId; чужая версия и неизвестный агент дают 404/not_found.

POST создаёт агента и версию 1, возвращает 201 и Location карточки. PUT добавляет новую неизменяемую версию, включая ACL и список источников. instructionsVersion — строковое представление номера конфигурации; автор/время/ID назначаются сервером. Старые диалоги остаются на прежней версии. Запрос принимает SaveAgentRequest из таблицы: непустые name/model.model/responseFormat, ненулевые списки и access, непустые UUID ссылок; contextTokens/maxOutputTokens положительны, temperature конечна и неотрицательна. Неизвестные ссылки — 409/conflict с откатом. Новых численных defaults не назначено; allowedTools и responseFormat пока сохраняются как настройки, исполнение ими не подтверждается.

DELETE удаляет только агента без диалогов, его версии и назначения; запись agent.deleted остаётся в аудите. Диалоги ссылаются на версии, поэтому наличие любого диалога даёт 409/conflict. Для запрета новых диалогов при сохранении архива используйте PUT со status=disabled. Изменения и аудит атомарны. Новому агенту при необходимости явно задайте область подразделений через /departments: один ACL не открывает его руководителю.
### Отправка сообщения агенту

POST /api/agent-chats/{chatId}/messages принимает SendAgentMessageRequest: prompt и useDocuments (по умолчанию true). Владелец берётся из сессии. Клиентские model/contextTokens/agentVersionId не задают конфигурацию и не меняют привязку. Обычный/чужой/неизвестный диалог, отсутствие назначения, неактивная последняя либо закреплённая версия — одинаковый 404/not_found. Auditor — 403. CSRF обязателен.

Используются модель, инструкции, contextTokens, temperature, maxOutputTokens и источники сохранённой версии диалога. Новая конфигурация не меняет старый диалог; отключение текущего агента прекращает генерацию. Nullable-параметры используют прежние настройки backend/провайдера; новые defaults не назначены. Температура должна представляться числом Single в SDK, иначе исполнение отклоняется 503. ResponseFormat передаётся как инструкция; структурированный JSON/schema не гарантируется. AllowedTools не запускает инструменты: инструменты не объявляются модели и не исполняются; запрос модели на tool call отклоняется.

UseDocuments=true выбирает до чтения файлов только доступные пользователю документы из активных источников закреплённой версии, с независимым ACL/владением и областью руководителя. Нет доступных документов — 403; пустой извлечённый текст — no_readable_documents. Чужие источники и общий каталог не используются как fallback. Перед embedding, поиском, моделью и выдачей повторно проверяются живая сессия, роль, назначение, состояние агента, история и документы. UseDocuments=false также проверяет документные зависимости истории. Недоступные старые сообщения исключаются из нового контекста; отзыв после подготовки контекста прерывает запрос 403/access_denied.

Ответ — один полный JSON сохранённого assistant со строковым ID и защищёнными documentLinks; streaming/SSE нет. Сначала сохраняются user и pending assistant, успех даёт completed, ошибка/отмена — failed без невыданного текста и технических исключений. Ошибка модели — 503/chat_generation_failed. Запись failed при отказе БД выполняется как отдельная попытка. Сообщения одного диалога сериализуются внутри одного backend-процесса; распределённая блокировка нескольких реплик не добавлена. История/экспорт также проверяют источники закреплённой версии. Уже отправленные данные нельзя отозвать задним числом.
### Задания обработки

GET /api/jobs и /api/jobs/{jobId}, POST /api/admin/jobs и /api/admin/jobs/retry работают с PostgreSQL независимо от режима фикстур. Роли — admin/knowledge_admin с текущим прямым или групповым назначением источника, к которому сейчас привязан документ. Авторство задания и роль admin сами по себе доступа не дают. Список фильтруется до limit/offset; порядок createdAtUtc DESC, id ASC. Чужой, отозванный и неизвестный ID — одинаковый 404/not_found; другие роли — 403.

POST /api/admin/jobs принимает `{"documentId":"UUID","knowledgeSourceId":"UUID"}`. knowledgeSourceId можно опустить или передать null, если доступный включённый источник ровно один. Несколько доступных источников требуют явного выбора (409/conflict); неназначенный или не связанный с документом источник — 404. Документ и источник должны быть включены; без сохранённых извлечения/фрагментов — 409. Произвольный путь, заявитель, claimToken и состояние из JSON не управляют постановкой.

POST /api/admin/jobs/retry принимает `{"jobId":"UUID"}` и создаёт новый UUID/attempt только для последней failed-попытки того же документа/источника. Активная попытка, устаревший ID попытки и повтор успешного задания — 409. Постановка сохраняется атомарно с аудитом; конкурирующие запросы не создают две активные попытки. Ответ 202 содержит ProcessingJobResponse со статусом queued и Location карточки задания. Численного лимита повторов не назначено.

Метаданные задания не дают чтение текста документа. При сохранённом назначении источник/документ можно отключить и всё ещё читать диагностический статус, но новая постановка/повтор запрещены. Отзыв назначения или удаление связи документа закрывают карточку и исключают задание из списка. Публичный DTO не содержит пути, хэшей, ключа извлечения, claimToken или текста исключения; warnings/failure — известные безопасные коды и сообщения.

Фоновый обработчик пока не подключён: 202 означает сохранённую очередь, а не выполненную индексацию. Внутренние claim/complete проверены отдельно; HTTP не позволяет клиенту самостоятельно завершить задание. /api/admin/documents/{documentId}/refresh пока остаётся отдельной заглушкой.

### Источники знаний

/api/admin/knowledge-sources работает с PostgreSQL независимо от фикстур. GET списка/карточки и PUT метаданных доступны knowledge_admin и admin только по текущему прямому либо групповому назначению. В списке сначала применяется ACL, затем limit/offset; порядок — id ASC, отключённые источники доступны управляющему для повторного включения. Неизвестный/закрытый ID — одинаковый 404/not_found; другие роли — 403. Назначение источнику не открывает автоматически документы.

POST — только admin, SaveKnowledgeSourceRequest с name/description/isEnabled/access. IsEnabled обязателен; description может быть пустой строкой, но не null. Создатель не получает назначения автоматически: если его нет в access, Location карточки после 201 вернёт 404 до явной выдачи доступа. Несуществующие ссылки ACL — 409 с откатом.

PUT использует UpdateKnowledgeSourceRequest: name/description/isEnabled. Поля access/actorId из JSON не применяются; менять ACL можно только через PUT /{sourceId}/access с ролью admin. Ответ содержит фактически сохранённый AccessPolicy, а не переданный лишний JSON. Изменения автора/времени/версии назначаются сервером и не входят в публичный DTO.

DELETE — только admin с назначением. Источник без связей удаляется вместе с его назначениями, аудит сохраняется. При ссылках документов, любых версий агентов или заданий — 409/conflict; используйте isEnabled=false для отключения без удаления истории. Операция и аудит атомарны; отзыв группы/прямого назначения действует при следующем чтении/изменении без нового входа.
### Роли и членство

| Метод | URL | JSON-тело | Успешный ответ |
|---|---|---|---|
| PUT | `/api/admin/groups/{groupId}/members` | `{"userIds":[]}` | 200 GroupResponse |
| PUT | `/api/admin/users/{userId}/role` | `{"roleId":"auditor"}` | 200 UserResponse |

Обе операции требуют admin и CSRF, сохраняют изменения и аудит в PostgreSQL независимо от API_FIXTURES_ENABLED. Смена роли отзывает прежние сессии; последнего admin нельзя понизить (409/last_administrator). Некорректные roleId/UUID — 400/validation_failed; неизвестный пользователь роли — 404/user_not_found; неизвестная группа или участник — 404/not_found. Пустой userIds очищает состав, дубли объединяются; группа должна уже существовать. Роли: user, department_head, knowledge_admin, admin, auditor. Остальной CRUD групп пока остаётся фикстурой.

### Назначения доступа

| Метод | URL | JSON-тело | Успешный ответ |
|---|---|---|---|
| PUT | `/api/admin/agents/{agentId}/access` | `{"access":{"userIds":[],"groupIds":[]}}` | 200 AccessPolicy |
| PUT | `/api/admin/knowledge-sources/{sourceId}/access` | `{"access":{"userIds":[],"groupIds":[]}}` | 200 AccessPolicy |
| PUT | `/api/admin/documents/{documentId}/access` | `{"access":{"userIds":[],"groupIds":[]}}` | 200 AccessPolicy |
| PUT | `/api/admin/audit-events/{eventId}/access` | `{"access":{"userIds":[],"groupIds":[]}}` | 200 AccessPolicy |

Четыре команды ACL требуют admin и CSRF, заменяют полный набор назначений и атомарно сохраняют аудит. AccessPolicy ответа: {"userIds":[],"groupIds":[]}; списки дедуплицируются, пустые списки отзывают назначения. Доступ владельца документа сохраняется. Назначение источника разрешает управление, но не чтение его документов. Некорректное тело — 400/validation_failed, отсутствующий объект — 404/not_found, отсутствующий пользователь/группа назначения — 409/conflict. Режим фикстур не влияет на эти команды. Объекты должны уже существовать; их CRUD этим дополнением не реализован.

Изменение контракта: ответы PUT документа /access и события аудита /access теперь содержат только AccessPolicy, вместо прежних фикстурных DocumentAdministrationResponse/AuditEventResponse. Содержимое и метаданные ресурсов не возвращаются как побочный результат выдачи прав. Основной /openapi/v1.json является актуальным контрактом; исторические planned-примеры этих ответов сохранены отдельно.

### Подразделения и границы ресурсов

| Метод | URL | JSON-тело | Успешный ответ |
|---|---|---|---|
| GET | `/api/admin/departments` | — | 200 DepartmentResponse[], limit/offset |
| POST | `/api/admin/departments` | `{"name":"Геология"}` | 201 DepartmentResponse |
| GET | `/api/admin/users/{userId}/departments` | — | 200 UserDepartmentsResponse |
| PUT | `/api/admin/users/{userId}/departments` | `{"departmentIds":["10000000-0000-0000-0000-000000000001"]}` | 200 UserDepartmentsResponse |
| GET | `/api/admin/agents/{agentId}/departments` | — | 200 DepartmentScopeResponse |
| PUT | `/api/admin/agents/{agentId}/departments` | `{"isSharedAcrossDepartments":false,"departmentIds":["10000000-0000-0000-0000-000000000001"]}` | 200 DepartmentScopeResponse |
| GET | `/api/admin/knowledge-sources/{sourceId}/departments` | — | 200 DepartmentScopeResponse |
| PUT | `/api/admin/knowledge-sources/{sourceId}/departments` | `{"isSharedAcrossDepartments":true,"departmentIds":[]}` | 200 DepartmentScopeResponse |
| GET | `/api/admin/documents/{documentId}/departments` | — | 200 DepartmentScopeResponse |
| PUT | `/api/admin/documents/{documentId}/departments` | `{"isSharedAcrossDepartments":true,"departmentIds":[]}` | 200 DepartmentScopeResponse |

Все десять операций реальные и требуют admin; изменяющие запросы также требуют CSRF. DepartmentResponse: {"id":"<uuid>","name":"Геология"}; UserDepartmentsResponse: {"userId":"<uuid>","departmentIds":[]}; DepartmentScopeResponse повторяет два поля запроса области. PUT заменяет весь список, дубли объединяются. Неизвестный пользователь/ресурс — 404/not_found; неизвестное подразделение в списке — 409/conflict с откатом; пустой UUID/имя или shared=true с непустым списком — 400/validation_failed. Подразделение создаётся через POST; пользователь и ресурсы должны уже существовать. Переименование/удаление подразделений не добавлены.

Руководителю нужны одновременно ресурсный ACL и пересечение его подразделений с подразделениями ресурса. Владение документом также не обходит эту границу. Для связанного с источниками документа дополнительно нужен хотя бы один источник в разрешённой области. Общий ресурс задаётся только явно: isSharedAcrossDepartments=true и departmentIds=[]; это снимает границу подразделений, но не выдаёт ACL и не делает папку публичной. Для общего документа с источником нужно также разрешить область источника. false с пустым списком закрывает ресурс руководителям. Остальные роли сохраняют правила ACL. Изменения и аудит атомарны; отзыв учитывается следующей проверкой, включая RAG и повторное использование истории. Существующие данные после миграции не получают подразделения/общий статус автоматически.

### Выбор серверного файла (BE-08, шаг 5.2а)

| Метод | Маршрут | Тело | Ответ |
|---|---|---|---|
| GET | `/api/admin/document-files` | —; query limit/offset | 200 ServerDocumentFileResponse[] |

Только системный admin; нужен вход. Возвращает поддерживаемые файлы DOCUMENT_ROOT:
sourceFileId, fileName без папки, sizeBytes, modifiedAtUtc. Текст, физические пути
и фрагменты не выдаются. Файлы не регистрируются автоматически; уже зарегистрированные
файлы также могут присутствовать. Бинарная загрузка и скачивание здесь отсутствуют.
Пагинация стандартная, порядок по внутреннему относительному имени (ordinal).
Непригодная/недоступная папка — 503/service_unavailable без серверного пути.

sourceFileId — непрозрачная защищённая ссылка для выбора файла, не UUID документа,
не cookie и не разрешение на содержимое. Клиент хранит значение как есть. При
повторном листинге представление ссылки может измениться. Она привязана к папке,
размеру и времени изменения, проверяется снова перед регистрацией. Это не хэш
содержимого и не гарантия неизменности байтов. TTL не назначен; проверка состояния
файла не заменяет будущую регистрацию по одному снимку байтов. Ссылки/junction
не обходятся; при разрешении проверяются все компоненты пути. Подмена значения
не позволяет выбрать произвольный путь. Для расшифровки после перезапуска нужны
сохранённые Data Protection keys. POST регистрации подключён, контракт ниже.

### Регистрация серверного документа (BE-08, шаг 5.2б)

| Метод | URL | Роли | JSON-тело | Успешный ответ |
|---|---|---|---|---|
| POST | `/api/admin/documents` | admin | `{"sourceFileId":"<значение из GET /api/admin/document-files>","knowledgeSourceIds":[],"access":{"userIds":[],"groupIds":[]}}` | 201 DocumentAdministrationResponse и Location карточки |

Сессионная cookie и CSRF обязательны. Все три поля обязательны; списки могут
быть пустыми, UUID — непустые, дубли объединяются. Владелец — текущий admin;
внешние ownerId/path/hash/isEnabled не применяются. Knowledge_admin не может
регистрировать файл и выдавать ACL. Режим фикстур и X-Fixture-Scenario не меняют
эту операцию. sourceFileId запроса — непрозрачная ссылка выбора; в ответе
document.sourceFileId — UUID зарегистрированного документа.

Хэш, извлечённый текст и фрагменты строятся из одного снимка байтов. Размер и
mtime сверяются с выбором. Документ, фрагменты, ACL, источники и аудит сохраняются
одной транзакцией с повторной проверкой роли. Текст и защищённая ссылка не
попадают в аудит/ответ. Исходный файл не изменяется. 201 не означает готовый
поисковый индекс: задание не создаётся, status/lastJobId пока null.

Ошибки: 400/validation_failed — тело; 400/invalid_source_file — ссылка;
400/no_readable_documents — нет текста; 409/source_file_changed — обновить
выбор; 409/document_already_registered — путь уже зарегистрирован;
409/document_reference_conflict — неизвестный пользователь/группа/источник;
503/service_unavailable — файл недоступен/не читается. Нет сессии — 401,
нет роли — 403, неверный CSRF — 400/invalid_csrf_token.
Одинаковые байты по разным путям допускаются как отдельные
документы. Выбор по размеру/mtime не гарантирует защиту от намеренного изменения
байтов с восстановлением этих метаданных.

### Административный каталог документов (BE-08, шаг 5.1)

| Метод | Маршрут | Тело | Ответ |
|---|---|---|---|
| GET | `/api/admin/documents` | —; query limit/offset | 200 DocumentAdministrationResponse[] |
| GET | `/api/admin/documents/{documentId}` | — | 200 DocumentAdministrationResponse; 404 для неизвестного/закрытого UUID |

Оба GET реальные при любом API_FIXTURES_ENABLED. Admin видит метаданные и ACL
всех документов, включая отключённые и документы без источников. Knowledge_admin
видит документ только при назначении всех его текущих источников напрямую или
через группы. Несколько оснований объединяются; отзыв последнего закрывает
ресурс. Документы без источников и владение не дают knowledge_admin права
администрирования. Назначение отключённого источника остаётся основанием для
метаданных: администратор должен видеть обслуживаемые отключённые ресурсы.
User/department_head/auditor — 403; без сессии — 401.

Список фильтруется до пагинации, упорядочен по UUID и возвращает X-Has-More/
X-Next-Offset. После загрузки страницы назначения проверяются снова.
DocumentAdministrationResponse содержит document и access.userIds/groupIds;
sourceFileId — UUID зарегистрированного документа, не путь к файлу. FileName
содержит только имя. Физические пути, текст/фрагменты, extractionKey и claimToken
не выдаются; файловая система не читается. Для knowledge_admin последнее
задание выбирается только среди текущих назначенных источников документа.
Наличие метаданных/ACL не разрешает чтение и download: они проверяют отдельные
права. Изменение ACL и регистрация доступны только системному admin.
Оставшиеся операции перечислены в таблице заглушек.

### Включение и отключение документа (BE-08, шаг 6.1)

| Метод | URL | Роли | JSON-тело | Успешный ответ |
|---|---|---|---|---|
| PUT | `/api/admin/documents/{documentId}/enabled` | admin; knowledge_admin всех источников | `{"isEnabled":false}` или `{"isEnabled":true}` | 200 DocumentAdministrationResponse |

Cookie/CSRF обязательны. isEnabled обязателен и принимает только boolean;
`{}`, null и строка вместо boolean — 400. Лишние поля не меняют ACL, владельца
или источники. Admin управляет любым документом, в том числе без источников;
knowledge_admin — только документом с непустым списком источников, все из
которых ему назначены прямо или через группы. Отключённые источники также
учитываются: эта операция предназначена для администрирования. Одна оставшаяся
группа сохраняет основание доступа, отсутствие назначения — запрет. Права
управления не дают чтение текста и скачивание.

Нет сессии — 401; неподходящая роль — 403; неизвестный/неназначенный документ —
одинаковый 404/not_found; неверный CSRF — 400/invalid_csrf_token. Роль, группы,
ACL источников и связи проверяются в транзакции под блокировками. Если во время
ожидания появился новый источник, запрос может вернуть 404; следующий запрос
проверит новый состав. Ошибка сохранения/аудита откатывает всё.

Изменение состояния повышает accessVersion и пишет document.enabled/disabled
с requestId. Повтор текущего состояния — no-op без новой версии и аудита.
Отключение закрывает последующие чтения/скачивание, поиск и повторные проверки
ссылок истории; уже отправленные данные отозвать нельзя. Повторное включение
не отменяет ACL/подразделения и не делает старую версию ссылки действующей.
Файл, фрагменты, ACL, источники и индекс не удаляются; индексация/обновление
payload индекса автоматически не запускаются. Фикстуры и X-Fixture-Scenario
операцию не подменяют.

## Заглушки — бизнес-логика ещё не реализована

Роли ниже дают доступ только к синтетическим ответам. При реализации обязательна отдельная проверка назначений каждого объекта. Активация/отключение агента задаётся полем status в PUT конфигурации; права задаются access. Источник знаний — логический каталог, не путь NAS. DELETE документа /index относится только к индексу, не к исходному файлу. Создание/повтор/refresh возвращают 202 с Location задания.

| Метод | URL | Роли | JSON-тело | Успешный ответ |
|---|---|---|---|---|
| PUT | `/api/admin/documents/{documentId}/sources` | knowledge_admin/admin | `{"knowledgeSourceIds":["70000000-0000-0000-0000-000000000001"]}` | 200 DocumentAdministrationResponse |
| POST | `/api/admin/documents/{documentId}/refresh` | knowledge_admin/admin | — | 202 ProcessingJobResponse |
| DELETE | `/api/admin/documents/{documentId}/index` | knowledge_admin/admin | — | 204 JSON |
| GET | `/api/admin/settings` | admin | — | 200 SystemSettingsResponse |
| PUT | `/api/admin/settings` | admin | `{"maxFileSizeBytes":null,"modelTimeoutSeconds":null,"maxConcurrentJobs":null}` | 200 SystemSettingsResponse |
| GET | `/api/admin/status` | admin | — | 200 SystemStatusResponse |

Без тела в таблице означает отсутствие JSON-тела. Заглушки удаления возвращают 204 без содержимого. Бизнес-реализация каждого контроллера остаётся соответствующей backend-карточкой; эта регистрация не закрывает её приёмку.

Чтение аудита реально: admin/auditor и отдельный текущий ACL события (прямой/группы), фильтрация до offset/limit, occurredAtUtc DESC/id ASC. Авторство и admin не дают неявного чтения. Неизвестный/закрытый eventId — 404. Changes не загружается и не выдаётся; отзыв применяется к следующему чтению.

### Группы и справочник ролей

GET/POST /api/admin/groups, GET/PUT/DELETE /api/admin/groups/{groupId} и GET /api/admin/roles работают с PostgreSQL в обоих режимах фикстур, только для admin. GET группы возвращает текущий состав. Создание/переименование принимает только name (непустое после Trim); членство, ID и автор из лишних JSON-полей не применяются. POST возвращает 201 с Location. Имена групп не уникальны: идентичность определяется UUID. Переименование не меняет состав или назначения; членство — отдельный PUT /members.

Списки используют общие limit/offset; порядок id ASC, административная роль фильтруется до пагинации. Неизвестная группа — 404/not_found. DELETE возвращает 409/conflict при наличии назначений агенту, источнику, документу или аудиту: сначала явно снять назначения. Иначе удаляются группа и её членство, другие группы/подразделения не затрагиваются. Изменения атомарны с аудитом; ошибка аудита откатывает всю команду. Роли читаются из справочника PostgreSQL (пять системных ролей); endpoint не изменяет их или права пользователя.

BE-06 проверяет объектную авторизацию действующих каналов и изоляцию незавершённых маршрутов. Полноценные административные операции и worker остаются отдельной функциональной работой и не объявляются готовыми при приёмке BE-06; перед подключением реальных данных обязательны объектная проверка и тесты отзыва. Выключенный режим фикстур возвращает 501/not_implemented; включённый — только синтетический контракт. Заголовок X-Fixture-Scenario не подменяет реальные обработчики документов или скачивания.

### Переименование обычного чата (BE-08)

`PATCH /api/chats/{chatId}` принимает `{"title":"Новое название"}` и возвращает
200 ChatDetailResponse: id/title/createdAtUtc/updatedAtUtc. Нужны действующая
сессия владельца и X-CSRF-TOKEN. Title обязателен, не состоит из пробелов,
длиной до существующих 200 символов; пробельные последовательности объединяются.
Лишние userId/agentId не меняют владельца/привязку. История и источники сохраняются.
Неверное название — 400/validation_failed, чужой/неизвестный/агентский диалог —
404/chat_not_found, аудитор — 403. Администратор меняет только собственные чаты.
Во время отправки сообщения PATCH ожидает завершения этой операции внутри
одного backend-процесса; ожидание отменяемо, после него доступ проверяется заново.
Сценарий `chats.rename` включён в текущие HTTP-фикстуры. Расширенный план BE-08 —
[ChatHistory.md](../../doc-reader.Application/Services/ChatHistory.md).

### Изменения и удаление диалогов во время генерации (BE-08)

PATCH и DELETE `/api/chats/{chatId}` и `/api/agent-chats/{chatId}` ожидают
окончания текущей отправки в этом чате. Ожидание отменяемо; затем проверяются
действующая сессия, роль, владелец и назначения агента. Координация действует
внутри одного backend-процесса. Отключённый агент не закрывает архив назначенного
владельца: его можно читать, переименовывать и удалять, но нельзя продолжать.
Отзыв назначения закрывает архив. DELETE возвращает 204 и удаляет сообщения
со связями на документы; исходники документов и версии агента сохраняются.
Повторное удаление и чтение удалённого чата возвращают 404. Автоматической
очистки истории нет до согласования срока хранения.

### Повторы сообщений (BE-08)

На POST `/api/chats/{chatId}/messages` и `/api/agent-chats/{chatId}/messages`
можно передать `Idempotency-Key: 11111111-1111-4111-8111-111111111111`.
Один ключ и то же эффективное тело возвращают прежний assistant ID/результат
без новых сообщений и inference. Порядок JSON-полей/пробелы вне строк не важны.
Изменённые prompt/useDocuments/contextTokens с прежним ключом —
409/idempotency_conflict; неверный/нулевой/повторный заголовок —
400/invalid_idempotency_key. Без заголовка повторная отправка создаёт сообщения.

Выполняющийся или оставшийся после аварии Pending —
409/message_request_in_progress. Сохранённая ошибка возвращает прежний code/status
с новым requestId; отменённый клиентом запрос — 409/message_request_interrupted.
Для новой попытки нужен новый UUID. Исчезнувший результат —
409/message_result_unavailable. NDJSON replay содержит только completed с полным
message, без повторных delta. Текущая сессия/ACL/источники проверяются снова;
403/404 при отзыве имеют приоритет над кэшем. Удалённый чат не восстанавливается.
Ключи сохраняются в PostgreSQL до удаления чата, TTL не назначен.

```http
POST /api/chats/<chatId>/messages
Content-Type: application/json
Idempotency-Key: 11111111-1111-4111-8111-111111111111
X-CSRF-TOKEN: <csrf-token>
Cookie: <session-and-csrf-cookies>

{"prompt":"Объясни результат","useDocuments":false}
```

Повтор использует тот же UUID. Намеренная новая отправка, включая тот же текст,
использует новый UUID. Frontend должен сохранять ключ попытки между сетевыми
повторами; изменения frontend в этой подзадаче не выполнялись.

### Ошибки запросов к модели (BE-07/08)

BE-08: контекст обычного и агентского чата ограничивается до вызова модели.
Сохраняются текущий вопрос и инструкции; история — только полные доступные
завершённые пары. Резерв ответа по умолчанию 512, служебный резерв 256;
переопределяются INFERENCE_MAX_OUTPUT_TOKENS/INFERENCE_CONTEXT_OVERHEAD_TOKENS.
Явный maxOutputTokens версии агента сохраняется. Оценка UTF-8 консервативная,
не точный tokenizer модели. В RAG остаётся последняя пара, если помещается
вместе с фрагментом; фрагменты сокращаются без разрыва Unicode-символов.
Непомещающийся вопрос/инструкции — 400/context_limit_exceeded, без обрезания
и вызова модели; сохранённый ответ получает failed. Источники ответа содержат
только вошедшие фрагменты. OpenAI-профиль разрешает меньший бюджет контекста,
но не увеличивает окно runtime. NDJSON при таком отказе ещё не начат.

POST `/query`, `/api/chats/{chatId}/messages` и `/api/agent-chats/{chatId}/messages`
возвращают общий problem+json с HTTP 503 и отдельными кодами
`inference_overloaded`, `inference_queue_timeout`, `inference_deadline_exceeded`,
`inference_timeout`, `inference_unavailable`. Примеры опубликованы в OpenAPI/503.
Уже начатый NDJSON завершается `error` с тем же requestId и логическим status=503,
без `completed`; HTTP остаётся 200. Прерванный prefix не является готовым ответом.
Повторять POST автоматически нельзя; перед ручным повтором следует проверить
историю. Отмена клиентом не подменяется timeout. Прочие сбои сохраняют прежние
`chat_generation_failed`/`query_failed`. Условия кодов, состояния и фикстуры —
в [контракте ошибок](../../doc-reader.Application/DTO/Errors/README.md).
