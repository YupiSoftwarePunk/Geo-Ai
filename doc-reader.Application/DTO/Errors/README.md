# Единый HTTP-контракт ошибок

Ошибки обработанных API-запросов возвращаются как `application/problem+json` с DTO `ApiErrorResponse`. DTO находится в Application/DTO/Errors; каталог кодов, фабрика ответа, интеграция MVC и middleware находятся в API. Domain/Application services не знают об HTTP.

Обязательные поля:

| Поле | Значение |
|---|---|
| `type` | Стабильный идентификатор `urn:doc-reader:error:{code}` |
| `title` | Безопасное сообщение для отображения; клиент не должен распознавать ошибку по его тексту |
| `status` | Численный HTTP-код, совпадает со статусом ответа |
| `code` | Стабильный код ошибки в snake_case |
| `requestId` | Совпадает с заголовком `X-Request-ID` |

Дополнительные поля: `errors` — словарь ошибок валидации; `supportedExtensions` — известные форматы при пустой библиотеке; `healthStatus` и `results` — безопасные статусы readiness. Неиспользуемые поля отсутствуют, а не передаются как null. `detail`, stack trace, exception message, SQL, пароли, содержимое запроса и внутренний traceId в ответ не включаются.

Пример валидации:

```json
{
  "type": "urn:doc-reader:error:validation_failed",
  "title": "Проверьте поля запроса.",
  "status": 400,
  "code": "validation_failed",
  "requestId": "example-request-001",
  "errors": {
    "contextTokens": ["Недопустимое значение поля."]
  }
}
```

Имена полей `errors` канонизируются в camelCase по известным DTO/параметрам действия, независимо от регистра входного JSON. Для ошибки всего тела или неизвестного пути используется `body`. Сообщения ModelState и вложенных исключений не копируются: парсер может цитировать переданное пользователем значение. Ошибка ручной проверки пустого prompt также имеет код `validation_failed` и поле `errors.prompt`.

## Каталог кодов

| HTTP | code | Причина |
|---|---|---|
| 400 | `invalid_request` | Общий некорректный запрос без более точной причины |
| 400 | `validation_failed` | DTO, JSON или параметры запроса не прошли проверку |
| 400 | `invalid_csrf_token` | Отсутствует/неверен CSRF-токен |
| 400 | `no_readable_documents` | Нет читаемых документов для запроса |
| 401 | `authentication_required` | Нет действительной сессии |
| 401 | `invalid_credentials` | Неверный вход или временная блокировка; существование аккаунта не раскрывается |
| 403 | `access_denied` | Недостаточно прав |
| 403 | `own_account_deletion_forbidden` | Попытка удалить свой аккаунт |
| 404 | `not_found` | Неизвестный маршрут/ресурс |
| 404 | `chat_not_found` | Чат отсутствует или недоступен владельцу запроса; эти случаи не различаются |
| 404 | `user_not_found` | Пользователь отсутствует в административной операции |
| 405 | `method_not_allowed` | Неподдерживаемый метод; стандартный Allow сохраняется |
| 409 | `username_already_exists` | Логин уже занят |
| 409 | `last_administrator` | Нельзя удалить последнего администратора |
| 409 | `user_owns_documents` | Перед удалением пользователя необходимо явно передать владение документами |
| 409 | `user_has_configuration_history` | Пользователь указан автором конфигурации; удаление заблокировано до согласования политики хранения истории |
| 409 | `conflict` | Общий конфликт состояния |
| 413 | `request_too_large` | Превышение размера запроса, если ошибка доступна API pipeline |
| 415 | `unsupported_media_type` | Неподдерживаемый Content-Type тела запроса |
| 429 | `rate_limit_exceeded` | Отказ существующего ограничителя частоты входа |
| 500 | `internal_error` | Необработанное исключение приложения |
| 503 | `service_unavailable` | Общая временная недоступность |
| 503 | `chat_generation_failed` | Не удалось завершить генерацию ответа чата |
| 503 | `query_failed` | Не удалось завершить /query |
| 503 | `dependencies_unavailable` | Readiness Unhealthy или Degraded |

Неописанный ошибочный HTTP-статус без собственного тела получает `http_error`, сохраняя фактический status. Переименование опубликованного кода — изменение контракта для потребителей. Добавление нового кода требует записи в каталог и HTTP-проверки соответствующего сценария.

## Request ID и обработка

- `RequestDiagnosticsMiddleware` задаёт request ID и logging scope до маршрутизации/авторизации. Правила допустимого входного ID сохранены: одна строка длиной 1–64, ASCII буквы/цифры и `-_.`; иначе генерируется UUID без дефисов.
- `ApiExceptionMiddleware` перехватывает исключения до начала отправки ответа. Отмена клиентом пробрасывается; она не превращается в искусственный 500. Известный BadHttpRequestException сохраняет свой HTTP-статус.
- `ApiErrorConfiguration` задаёт общий ответ MVC-валидации и отключает автоматическое преобразование пустых MVC-результатов в другой ProblemDetails.
- `ApiErrors` создаёт одинаковое тело для контроллеров, cookie challenge/forbid, CSRF и rate limiter.
- StatusCodePages заполняет пустые ошибки, включая 404/405/415; уже сформированные ответы не переписывает.
- `Cache-Control: no-store` и `X-Request-ID` устанавливаются для успешных и ошибочных ответов.

HEAD не содержит тела по правилам HTTP. Ошибки до попадания запроса в приложение (TLS, некорректная HTTP-строка, отказ reverse proxy), разрыв соединения и исключения после начала отправки тела нельзя обещать преобразовать в JSON этим middleware. Startup-диагностика до открытия HTTP также остаётся консольной диагностикой конфигурации без request ID.

## Readiness и совместимость

Успешные DTO, маршруты и HTTP-коды сохранены. Ошибочные тела намеренно заменены: больше нет разных `{ error }`, пустых 401/403/404 и стандартного MVC ValidationProblemDetails. Потребитель читает `code` и `requestId`, а пользователю показывает `title`. Старое поле `error` не добавляется как дублирующий alias.

`GET /health/live` и успешный `/health/ready` сохраняют прежний JSON. При readiness 503 теперь приходит общий `ApiErrorResponse`:

```json
{
  "type": "urn:doc-reader:error:dependencies_unavailable",
  "title": "Зависимости сервиса не готовы.",
  "status": 503,
  "code": "dependencies_unavailable",
  "requestId": "example-request-002",
  "healthStatus": "Unhealthy",
  "results": {
    "postgres": { "status": "Unhealthy" },
    "ollama": { "status": "Healthy" },
    "qdrant": { "status": "Healthy" }
  }
}
```

Это изменение с прежнего строкового `status` при ошибке health: для агрегированного состояния теперь используется `healthStatus`. Description/data/исключения проверок не возвращаются.

Ошибка сохранённого сообщения (`ChatMessageResponse.error`) и `ProcessingIssue` фонового задания — данные состояния, а не HTTP-ответ; они не оборачиваются в HTTP DTO. Контракт ошибки не назначает SLA. Правила страниц, конфигурация лимитов и ID описаны в [контракте пагинации](../Pagination/README.md).

## Проверка и статус BE-02

JSON-фикстуры: `doc-reader.Tests/Fixtures/DTO/errors.json`. HTTP-проверки: `ApiErrorHttpTests`; они используют production AddBackend/UseBackend с настоящими cookie, CSRF и rate limiter, заменяя только внешние хранилища/генератор. Smoke-health проверяет общий конверт на настоящем API и временной PostgreSQL. Старые HTTP-проверки health/DTO и тесты onion-границ сохранены.

Первый пункт BE-02 (описание DTO) подготовлен к закрытию после ревью моделей. Эта подзадача реализует общий HTTP-контракт ошибок и соответствующий критерий приёмки. Правила идентификаторов, пагинации и действующей валидации реализованы и описаны в [Pagination/README.md](../Pagination/README.md); второй пункт подготовлен к закрытию после ревью. Публикация OpenAPI и полный набор HTTP-фикстур endpoint выполняются после него.
