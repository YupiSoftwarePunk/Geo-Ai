# Локальный запуск backend Geo-AI

Единый формат HTTP-ошибок: [поля, коды и совместимость](../doc-reader.Application/DTO/Errors/README.md).

DTO и статус операций BE-02 описаны в [каталоге контрактов](../doc-reader.Application/DTO/README.md).

OpenAPI: `GET /openapi/v1.json`; [получение схемы, экспорт без БД и описание выдачи ответа чата](OpenApi/README.md).

[HTTP-фикстуры и комплект контракта](../doc-reader.Tests/Fixtures/HTTP/README.md): 51 пример действующего и 219 примеров планируемого API; не требуют запуска внешних сервисов. [Будущий контракт](OpenApi/PlannedApi.md) фиксирует 26 операций с явным статусом planned, без реализации endpoint.

Разделение HTTP, бизнес-логики и инфраструктуры описано в [схеме слоёв](Architecture.md).

PostgreSQL: [конфигурация EF, secret files и команды миграций](../doc-reader.Infrastructure/Persistence/README.md).

Роли: [матрица полномочий по разделу 7 ТЗ](../doc-reader.Application/Authorization/README.md). Системный администратор не получает автоматического доступа к чужой истории или документам. `useDocuments=true` работает для явно зарегистрированных и назначенных документов; [команды регистрации, отзыва доступа и работа с историей](../doc-reader.Infrastructure/Documents/README.md). Незарегистрированная общая папка остаётся закрытой.

Backend — ASP.NET Core **.NET 10**. Frontend для сборки, запуска и проверки API не требуется.

Параметры модели, Qdrant, RAG и директорий: [контракт конфигурации](../doc-reader.Infrastructure/Configuration/ModelAndStorage.md).

## Сборка и серверные тесты

Из корня репозитория, с установленным .NET 10 SDK:

```powershell
dotnet restore doc-reader.slnx
dotnet build doc-reader.slnx --no-restore
dotnet test doc-reader.slnx --no-build --no-restore
```

Обычные тесты не требуют PostgreSQL, Docker, Ollama или Qdrant. Одиннадцать интеграционных тестов категории `PostgreSQL` при этом явно пропускаются; `pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-database.ps1` запускает их на одноразовых PostgreSQL/Qdrant с синтетической моделью. [Схема и сценарии проверок](../doc-reader.Infrastructure/Persistence/README.md). Отдельный smoke-тест API описан ниже.

## Запуск backend через Docker Compose

Требуются работающий Docker Desktop с Linux containers и PowerShell. Из корня репозитория:

```powershell
.\setup-local.ps1
docker compose -f compose.yaml -f deploy/compose.debug.yaml up -d --build app
docker compose ps
curl.exe -i http://127.0.0.1:5080/health/live
curl.exe -i http://127.0.0.1:5080/health/ready
```

`setup-local.ps1` подготавливает локальные конфигурационные файлы, external volume PostgreSQL и запускает БД. Он сохраняет существующие учётные данные. Команда `up ... app` запускает backend с PostgreSQL, не запускает frontend. Ollama и Qdrant в текущей конфигурации запускаются внутри backend-контейнера.

Основной Compose не публикует порт backend. Overlay `compose.debug.yaml` открывает его только на loopback для локальных HTTP-инструментов; браузерные сессии используют HTTPS через Nginx. Для CPU-only машины запустите `setup-local.ps1 -Cpu` и добавьте `-f deploy/compose.cpu.yaml` к команде Compose. GPU остаётся включённым по умолчанию.

Первый запуск может загружать модели. Пока выполняются миграции, создание первого администратора и подготовка локальных сервисов, HTTP ещё не слушает порт. Следить за запуском можно командой `docker compose logs -f app`; не публикуйте логи без проверки содержимого.

Адрес backend: **http://127.0.0.1:5080**. В контейнере приложение слушает 8080. Проверка контейнера обращается к `/health/ready` и учитывает PostgreSQL, Ollama и Qdrant.

`start.cmd` и `start.ps1` предназначены для полного стека с frontend. Они не нужны для backend-only запуска. Остановка только backend:

```powershell
docker compose stop app
```

## Прямой запуск через dotnet

Требуются .NET 10 SDK и доступный PostgreSQL. Текущий Compose не публикует PostgreSQL на host: адрес `localhost:5432` ниже подходит для отдельно установленной/опубликованной тестовой БД. Не используйте для отладки рабочую БД: при запуске выполняются миграции.

Из корня репозитория задайте настройки в текущем PowerShell-процессе:

```powershell
$env:ConnectionStrings__ChatDatabase = 'Host=127.0.0.1;Port=5432;Database=docreader;Username=docreader;Password=ЗАМЕНИТЕ_ЛОКАЛЬНО'
$env:INITIAL_ADMIN_USERNAME = 'admin'
# PowerShell 7: ввод без отображения пароля. Для первого запуска нужны 12–128 символов.
$env:INITIAL_ADMIN_PASSWORD = Read-Host 'Пароль первого администратора' -MaskInput
$env:START_LOCAL_SERVICES = 'false'
$env:DOCUMENT_ROOT = Join-Path (Get-Location) 'doc-reader/documents'
$env:OLLAMA_URL = 'http://127.0.0.1:11434'
$env:QDRANT_HOST = '127.0.0.1'
$env:QDRANT_HTTP_PORT = '6333'
$env:QDRANT_GRPC_PORT = '6334'

dotnet run --project doc-reader/doc-reader.csproj --no-launch-profile --urls http://127.0.0.1:5080
```

При существующих пользователях bootstrap-пароль не меняет их пароли. При `START_LOCAL_SERVICES=false` приложение не запускает Ollama и Qdrant: для генерации/поиска запустите их отдельно. Если они недоступны, API может запуститься при работающей PostgreSQL: `/health/live` вернёт 200, `/health/ready` — 503.

`--no-launch-profile --urls ...` задаёт адрес явно. Если запускать с профилем из launchSettings.json, его адрес также 5080; порт 8080 относится к контейнеру.

Для подключения к БД используется `ConnectionStrings__ChatDatabase` или путь `ConnectionStrings__ChatDatabase_FILE`; непустой `_FILE` имеет приоритет. В Compose пароль PostgreSQL тоже передаётся через файл. `.env` читается из рабочего каталога до создания конфигурации, переменные процесса имеют приоритет. [Полный контракт конфигурации БД](../doc-reader.Infrastructure/Configuration/README.md).

## Health endpoints

Оба endpoint доступны без входа, возвращают JSON и `Cache-Control: no-store`. Даже при переданной session cookie health не выполняет проверку сессии в БД.

| Endpoint | HTTP | Значение |
|---|---|---|
| `/health/live` | 200, `Healthy` | HTTP-процесс работает; зависимости не проверяются |
| `/health/ready` | 200, `Healthy` | Все проверки зависимостей успешны |
| `/health/ready` | 503, `Unhealthy` или `Degraded` | Хотя бы одна зависимость не готова |

Readiness проверяет:

- `postgres`: EF/Npgsql может открыть подключение к БД.
- `ollama`: `GET {OLLAMA_URL}/api/tags` отвечает успешным HTTP-кодом.
- `qdrant`: `GET http://{QDRANT_HOST}:{QDRANT_HTTP_PORT}/healthz` отвечает успешным HTTP-кодом.

Проверки не выполняют inference, не скачивают модели и не меняют индекс. Успешная readiness не подтверждает наличие конкретной модели, доступность gRPC Qdrant, полноту индекса или качество ответа. Все три зависимости входят в текущую readiness, даже если пользователь собирается работать без документов.

Таймаут каждой проверки задаётся `HEALTH_CHECK_TIMEOUT_SECONDS`, по умолчанию 2 секунды. Проверки выполняются параллельно с cancellation token. Это техническая настройка диагностики, а не обещанное время ответа модели. Контейнерный probe ограничен 7 секундами, Docker healthcheck — 8; увеличение таймаута проверки сверх этих значений требует отдельного согласования конфигурации контейнера.

Пример тела при отказе зависимости:

```json
{
  "status": "Unhealthy",
  "requestId": "review-001",
  "results": {
    "postgres": { "status": "Healthy" },
    "ollama": { "status": "Unhealthy" },
    "qdrant": { "status": "Healthy" }
  }
}
```

Исключения, строки подключения, адреса и тела upstream-ответов не включаются в health JSON. Endpoint `/health/alive` не предусмотрен; используйте `/health/live`.

Политика старта сохранена: неверная конфигурация завершает процесс с безопасной диагностикой; ошибка миграций/bootstrap или подготовки локальных сервисов не позволяет открыть HTTP. При потере БД после успешного старта live продолжает отвечать, а ready возвращает 503. Это не фоновая инициализация и не механизм автоматического восстановления зависимостей.

## Идентификатор запроса

Каждый HTTP-ответ, прошедший через приложение, содержит `X-Request-ID`, включая отказы авторизации, rate limit и серверные ошибки. Идентификатор доступен в logging scope как `RequestId`; console logger выводит scopes. Health JSON и ProblemDetails содержат поле `requestId`. Для остальных форматов ошибок используйте заголовок.

Можно передать один `X-Request-ID` длиной 1–64 символа: латинские буквы, цифры, `-`, `_`, `.`. Корректное значение сохраняется; отсутствующее, слишком длинное, недопустимое или множественное заменяется новым GUID без дефисов. Этот идентификатор служит корреляции и не является доказательством личности клиента.

```powershell
curl.exe -i -H 'X-Request-ID: review-001' http://127.0.0.1:5080/health/live
curl.exe -i -H 'X-Request-ID: review-002' http://127.0.0.1:5080/api/auth/me
```

Ожидаются 200 и 401 соответственно, с переданными ID в заголовках. Ошибки до входа запроса в ASP.NET Core (например, отклонение HTTP-сервером повреждённого запроса) этим middleware не покрываются. При уже начатой передаче ответа приложение не может заменить его новым ProblemDetails.

## Изолированный smoke-тест без frontend

Требуются PowerShell 7, .NET 10 SDK, восстановленные NuGet-пакеты и Docker Engine. Из корня репозитория:

```powershell
pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-health.ps1
```

Скрипт создаёт отдельный PostgreSQL-контейнер с уникальным именем и временными данными, выбирает свободный localhost-порт, запускает настоящий собранный backend, выполняет миграции/bootstrap и проверки HTTP. Пользовательские volumes и `.env` не используются. Адреса Ollama/Qdrant намеренно недоступны: проверяется реальный отказ зависимостей, а не генерация ответа.

Проверяются live=200, ready=503 с postgres=Healthy и недоступными AI-сервисами, request ID на 200/400/401/503, успешный вход тестового пользователя, затем live=200 с его cookie и postgres=Unhealthy после остановки тестовой БД. Созданные тестом процессы и контейнер удаляются; при ошибке сохраняется временный каталог с диагностикой. Итоговый успешный ready=200 для HTTP-контроллера проверяется компонентными тестами с контролируемыми зависимостями; работа настоящих моделей относится к следующей интеграционной проверке.
