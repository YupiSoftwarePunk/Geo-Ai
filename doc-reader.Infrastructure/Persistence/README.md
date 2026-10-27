# PostgreSQL и инструменты миграций

## Ответственность слоёв

Domain содержит сущности без зависимости от EF. `ChatDbContext`, единственная design-time factory, конфигурация хранения, миграции и snapshot находятся в Infrastructure. API вызывает инициализацию БД при старте; собственная factory в API не нужна.

Текущая схема: `users`, `auth_sessions`, `chats`, `chat_messages`. Применяются миграции `20261019110116_InitialChatSchema` и `20261020084057_AccountsAndChatOwnership`. Эта подзадача BE-03 не изменяет схему или историю миграций. Группы, справочник ролей, агенты/версии, документы/фрагменты, задания и аудит будут добавлены следующими подзадачами.

## Конфигурация

Приложение и factory используют `DatabaseConfiguration.GetConnectionString` и общий загрузчик `Configuration/SecretConfiguration.cs`.

- `.env` читается только из текущей рабочей директории. Переменные процесса имеют приоритет над `.env`.
- Обязательный ключ: `ConnectionStrings__ChatDatabase` (в IConfiguration — `ConnectionStrings:ChatDatabase`). Требуются Host, Database и Username; пароль может предоставляться поддерживаемым PostgreSQL способом аутентификации.
- Factory применяет аргументы после переменных окружения: `--ConnectionStrings:ChatDatabase` либо `--ConnectionStrings:ChatDatabase_FILE`. Не передавайте реальные пароли в аргументах: их может сохранить shell history или список процессов.
- Если задан `ConnectionStrings__ChatDatabase_FILE`, содержимое файла имеет приоритет над inline-строкой, в том числе переданной аргументом. Аргумент с `_FILE` может изменить сам путь файла. Это соответствует действующему приоритету secret files в API.
- Завершающие CR/LF в файле удаляются; значение не записывается в окружение процесса.
- Отсутствующий, недоступный, пустой файл или некорректная строка подключения приводят к отказу без запасной БД. Диагностика не включает содержимое, путь или вложенное исключение.
- API также загружает `INITIAL_ADMIN_PASSWORD_FILE` и `Kestrel__Certificates__Default__Password_FILE`. EF factory читает только секрет БД: миграциям не нужны bootstrap и TLS.
- Factory не поднимает HTTP, не создаёт администратора и не запускает модель или Qdrant. Её создание не открывает подключение к БД.

## Команды

Из корня репозитория восстановите инструмент, закреплённый в `.config/dotnet-tools.json` (10.0.11, соответствует EF Core Design):

```powershell
dotnet tool restore
dotnet restore doc-reader.slnx
dotnet build doc-reader.slnx --configuration Release --no-restore
```

Настройки предварительно передайте через окружение или файл секретов. Для чтения локального `doc-reader/.env` выполняйте команды из `doc-reader`, используя `--project ../doc-reader.Infrastructure --startup-project .`.

Из корня при уже заданной конфигурации:

```powershell
# Метаданные миграций без подключения к БД.
dotnet ef migrations list --no-connect --project doc-reader.Infrastructure --startup-project doc-reader --configuration Release --no-build
dotnet ef migrations has-pending-model-changes --project doc-reader.Infrastructure --startup-project doc-reader --configuration Release --no-build

# Идемпотентный SQL в игнорируемой директории сборки.
dotnet ef migrations script --idempotent --project doc-reader.Infrastructure --startup-project doc-reader --configuration Release --no-build --output doc-reader.Infrastructure/obj/migrations.sql

# Меняет указанную БД: сначала проверьте назначение конфигурации.
dotnet ef database update --project doc-reader.Infrastructure --startup-project doc-reader --configuration Release --no-build
```

`list --no-connect` не определяет, какие миграции применены к конкретной БД; сообщение о неизвестном pending status ожидаемо. `has-pending-model-changes` сравнивает модель со snapshot, а не с живой схемой. Генерация SQL также не доказывает его успешное применение. Проверки пустой БД, повторного применения и обновления заполненной БД должны выполняться отдельно на изолированной PostgreSQL.

Существующая проверка запуска и миграций: `pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-health.ps1`. Требуется работающий Docker Engine с Linux containers. Протокол подзадач — [серверные проверки](../../doc-reader.Tests/README.md).
