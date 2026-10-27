# Onion-архитектура backend

Backend состоит из четырёх проектов. `doc-reader` — исполняемый API-проект; его путь и имя сохранены для Docker, Visual Studio и локальных команд. Остальные проекты — библиотеки слоёв.

```text
doc-reader.Domain/
  Entities/               Пользователи, сессии, чаты, сообщения

doc-reader.Application/
  DTO/                    Данные запросов и ответов
    Accounts/             Вход, CSRF, пользователи
    Diagnostics/          Именованные ответы health и корневого маршрута
    Chats/                Диалоги, сообщения, query
    Agents/               Данные и настройки агентов
    Documents/            Документы и цитаты
    Jobs/                 Задания обработки
    Administration/       Роли и аудит
    Processing/           Статусы и ошибки обработки
    Serialization/        Преобразование enum в JSON
  Contracts/              Интерфейсы хранилищ, генератора, документов, пользователя и хэширования
  Services/               AccountService, ChatService, QueryService
  Models/                 Внутренние данные сценариев: история, результат генерации, результат входа
  Options/                Настройки, нужные сервисам приложения
  Exceptions/             Исключения сценариев приложения

doc-reader.Infrastructure/
  Persistence/            DbContext, EF factory, SQL-хранилища, инициализация БД
    Migrations/           История EF-миграций и snapshot
  AI/                     Ollama/Qdrant, RAG
  Documents/              Чтение файлов и извлечение текста
  Authentication/         Реализация хэширования паролей
  Configuration/          Разбор настроек БД, моделей и хранилищ
  Health/                 Проверки PostgreSQL/Ollama/Qdrant
  Hosting/                Управление локальными процессами Ollama/Qdrant
  DependencyInjection.cs  Регистрация реализаций инфраструктуры

doc-reader/               API
  Controllers/            Прикладные маршруты, query, health и корневой маршрут
  Authentication/         Чтение claims и проверка cookie
  Middleware/             Request ID и отдельная граница необработанных исключений
  Errors/                 Каталог кодов, единый HTTP-ответ, настройка MVC-валидации
  Pagination/             Проверка query-параметров и HTTP-заголовки страниц
  OpenApi/                Публикация служебного документа и описание действующего HTTP API
  Health/                 Формирование HTTP-ответа диагностики
  Configuration/          Сборка зависимостей и порядок HTTP middleware
  Program.cs              Чтение конфигурации, инициализация и запуск

doc-reader.Tests/
  Fixtures/DTO/            JSON-данные тестов
  Fixtures/HTTP/           Запросы/ответы действующего API, manifest и инструкция передачи
  HttpFixtureTests.cs      Проверка фикстур через HTTP-конвейер и экспорт комплекта
  HttpContractSchema.cs    Общий серверный тестовый валидатор схем OpenAPI
  PlannedHttpContractTests.cs Проверки будущего контракта и mock-потребления по HTTP
  PlannedHttpFixtures.cs   Синтетические HTTP-примеры будущих операций
  scripts/                Smoke-проверки
  ArchitectureTests.cs    Проверки границ слоёв и модели БД
```

## Зависимости

```mermaid
flowchart LR
  API[API: doc-reader] --> Application
  API --> Infrastructure
  Infrastructure --> Application
  Infrastructure --> Domain
  Application --> Domain
```

`Domain` не ссылается на другие проекты и не знает о HTTP, EF или JSON. `Application` ссылается только на Domain; из пакетов использует абстракцию логирования. `Infrastructure` реализует интерфейсы Application и знает о EF, Ollama, Qdrant, файлах и технической конфигурации. Только API знает о маршрутах, cookies, CSRF и HTTP-кодах. API выбирает и соединяет реализации в composition root.

Ссылка API на Infrastructure нужна для подключения реализаций при запуске, а не для вызова БД из контроллеров. API-контроллеры вызывают сервисы Application. Сервисы обращаются к интерфейсам из Application/Contracts. Реализации находятся в Infrastructure. `ICurrentUser` реализуется в API, поскольку именно HTTP-слой читает claims.

`IUserPasswordHasher` также принадлежит Application/Contracts. Его реализация в Infrastructure использует прежний ASP.NET Identity PasswordHasher: бизнес-логика входа не зависит от ASP.NET, формат сохранённых хэшей сохранён. FrameworkReference на ASP.NET остаётся только у внешних слоёв Infrastructure/API; внутренние слои его не используют.

## Что означает каждая категория

- **Entity** — сущность предметной области, например пользователь или чат. Лежит в Domain/Entities.
- **DTO** — данные, которые принимает/возвращает API, например SendChatMessageRequest или UserResponse. Лежат в Application/DTO с namespace по папке.
- **Contract** — C#-интерфейс зависимости, например IChatStore или IAnswerGenerator. Лежит в Application/Contracts.
- **Model** — внутренний результат или вход сценария, например ChatAnswer и ConversationTurn. Не становится HTTP-контрактом автоматически.
- **Fixture** — синтетические данные для теста. JSON-файлы находятся только в тестовом проекте, не в production-слое DTO.

Термин «HTTP-контракт» в документации обозначает всю договорённость API (маршруты, DTO, статусы). Папка `Contracts` в C# содержит только интерфейсы, а не DTO.

Папки `Draft`, `Examples`, `Services/Abstractions`, `Data/Entities`, `Endpoints` и прежняя вложенная Infrastructure в API удалены. API агентов, документов и заданий ещё не реализованы: их DTO лежат в обычных предметных папках, а статус операций описан в [каталоге DTO](../doc-reader.Application/DTO/README.md). Наличие DTO не объявляет endpoint работающим. Хранение агентов/версий/источников описано в [схеме](../doc-reader.Infrastructure/Persistence/Agents.md): Domain — сущности, Application — валидация/порты, Infrastructure/Persistence — mapping, SQL и транзакции. [AgentChatService и IAgentChatStore](../doc-reader.Infrastructure/Persistence/ChatAgentBinding.md) создают закреплённые привязки в слое хранения; текущие HTTP чаты работают с legacy-диалогами и пока не исполняют конфигурации агентов.

## Миграции и запуск

Адресные документы: Domain содержит Document/назначения, MessageDocumentReference и AuditEvent; Application — порты каталога/чтения/валидации и DocumentCatalogService. Infrastructure реализует SQL-проверки, снимки файлов и фильтр Qdrant. API/Commands содержит только серверную точку входа обслуживания с аутентификацией администратора; правила и аудит не находятся в парсере аргументов. [Сценарии и ограничения](../doc-reader.Infrastructure/Documents/README.md).

Модель ролей и возможностей разделена по слоям: Domain/Authorization/SystemRoles, Application/Authorization/Permissions, API/Authentication/AuthorizationConfiguration. Пять ролей раздела 7 ТЗ сохраняются новой миграцией SpecificationRolesAndAccess. Право управлять системой не означает доступ к чужой истории; ресурсные ACL будут добавлены с соответствующими сущностями. [Матрица и ограничения](../doc-reader.Application/Authorization/README.md).

DbContext, factory, миграции и snapshot находятся в одной сборке Infrastructure. При переносе слоёв исходные две миграции и их SQL сохранились. BE-03 добавляет последовательные миграции: `UsersGroupsAndRoles` создаёт роли, группы и членство, связывая существующее поле роли пользователя со справочником. Domain содержит `AppRole`, `AppGroup`, `GroupMembership` без зависимости от EF; DTO и HTTP-маршруты этим шагом не меняются. `ArchitectureTests` проверяет `HasPendingModelChanges() == false` и историю миграций без подключения к БД. Подробные ограничения и проверки — [схема PostgreSQL](../doc-reader.Infrastructure/Persistence/README.md).

При использовании EF tools целевой проект миграций — `doc-reader.Infrastructure`, startup project — `doc-reader`. Единственная factory находится в Infrastructure; дубликат из API удалён. Factory читает `.env` только из текущего рабочего каталога, переменные окружения и аргументы; общий загрузчик secret files и валидация строки подключения также находятся в Infrastructure. Для локальной конфигурации API запускайте EF из каталога `doc-reader` с `--project ../doc-reader.Infrastructure --startup-project .`. Версия dotnet-ef 10.0.11 закреплена в локальном manifest; восстановление — `dotnet tool restore`. [Приоритеты настроек и команды](../doc-reader.Infrastructure/Persistence/README.md).

Команды из корня:

```powershell
dotnet restore doc-reader.slnx
dotnet build doc-reader.slnx --no-restore
dotnet test doc-reader.slnx --no-build --no-restore
dotnet run --project doc-reader --no-launch-profile
```

Для последней команды обязательные настройки должны быть переданы окружением; `.env` по-прежнему читается из рабочего каталога. Для чтения `doc-reader/.env` используйте запуск из каталога API согласно [инструкции](README.md).

Dockerfile копирует csproj всех слоёв перед restore. CI собирает/проверяет решение целиком с .NET 10. Маршруты и успешные JSON-ответы сохранены; `/query` обслуживает QueryController, `/` — ServiceController. Обработка запроса чата и RAG не менялись. Технический health остаётся независимым от проверки сессии.

## Проверки

- Все прежние unit/HTTP-тесты.
- Новые проверки направления зависимостей сборок и отсутствия зависимости Domain/Application от EF и ASP.NET.
- Проверка snapshot и идентификаторов миграций.
- Smoke на временной PostgreSQL: миграции, bootstrap, вход, права, сообщения, query и health.
- Сборка Docker-образа для Linux; рабочие контейнеры при проверке не заменяются.

Фактические команды и результаты записаны в [протоколе](../doc-reader.Tests/README.md). Это архитектурный рефакторинг: единые HTTP-ошибки описаны в [контракте ошибок](../doc-reader.Application/DTO/Errors/README.md); публикация OpenAPI остаётся следующей подзадачей BE-02.
