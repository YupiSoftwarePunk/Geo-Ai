# BE-02: HTTP-фикстуры

Данные синтетические. `current-api.json` содержит 70 записей действующего API, включая пустой каталог документов и отказ чтения неизвестного документа. Общие для сервера и тестов `doc-reader/Fixtures/planned-api.json` и `management-api.json` содержат 247 сохранённых сценариев контракта; 206 относятся к 44 оставшимся заглушкам. Backend выдаёт сценарии оставшихся заглушек при `API_FIXTURES_ENABLED=true`; отдельный mock-сервер не требуется. Каталог, карточка и скачивание документа работают с реальными данными и не подменяются фикстурами. Настройка, URL и тела запросов — [в справочнике API](../../../doc-reader/OpenApi/Api.md). Для запуска приложения по-прежнему нужны его конфигурация и PostgreSQL; тесты фикстур используют изолированный TestServer.

## Получить готовый комплект

Дополнение BE-06: успешные сообщения и ответы /query содержат documentLinks; без документов это []. DTO-пример с documentId/fileName/downloadUrl сохранён в Fixtures/DTO/current-api.json. Имена в sources — отображение, не ID; URI берётся из documentLinks и разрешается относительно backend. Ссылки действуют только при актуальной сессии и назначениях; сохранённый URL не является доступом. Снимки OpenAPI и текущие HTTP-примеры обновлены; исторические примеры служат контрактом, а не разрешением на ресурс.

Из корня репозитория:

```powershell
dotnet test doc-reader.Tests/doc-reader.Tests.csproj -c Release --filter "FullyQualifiedName~HttpFixtureTests|FullyQualifiedName~PlannedHttpContractTests|FullyQualifiedName~FixtureEndpointHttpTests"
```

Результат — `doc-reader.Tests/bin/Release/net10.0/HttpContract/`:

| Файл | Назначение |
|---|---|
| `openapi.v1.json` | Схема действующего HTTP API |
| `http-fixtures.json` | Полные обмены запрос/ответ действующих операций, включая отказы |
| `planned-openapi.v1.json` | Базовый контракт 26 операций BE-02; бизнес-логика ещё не реализована |
| `planned-http-fixtures.json` | 219 синтетических HTTP-примеров будущих операций, включая ошибки и состояния обработки |
| `planned-dto.json` | Отдельные примеры payload; транспортный контракт определяется planned-openapi.v1.json |
| `PlannedApi.md` | Таблица 26 будущих операций, права, ошибки, пагинация и решения для ревью |
| `fixtures-openapi.v1.json` | Фактические схемы 51 зарегистрированной заглушки |
| `management-http-fixtures.json` | Дополнительные 28 сценариев заглушек; используются вместе с planned-http-fixtures.json |
| `Api.md` | Все 82 операции, статусы реализации и JSON-тела запросов |
| `manifest.json` | Версия комплекта и явный статус каждого файла |
| `README.md` | Эта инструкция |

CI публикует каталог артефактом `backend-http-contract-v1` после успешных серверных проверок. Совмещайте файлы из одного запуска CI/коммита. Версия v1 обозначает контракт, а не версию модели; schemaVersion manifest теперь 2 (добавлены планируемые HTTP-файлы). Действующий набор формируется с настройками страниц 50/100; у работающего сервера нужно учитывать его OpenAPI и конфигурацию. Планируемый документ ссылается на те же ключи настроек, без фиксирования новых численных лимитов.

## Формат сценария

Корень содержит schemaVersion, apiVersion, availability и массив scenarios. Для действующих операций availability=implemented, для будущих — planned также у каждой операции/сценария. Выбирайте по стабильному id, например `messages.completed` (действующий), `AgentChats_Create.success`, `Jobs_Get.failed`, `AdminJobs_Retry.success` (планируемые). precondition описывает нужное состояние. Каждый сценарий независим; порядок элементов не является исполняемым сценарием входа/выхода.

- `operationId` и `routeTemplate` связывают пример с OpenAPI. У routing-ошибок неизвестного пути/метода они null: таких операций в OpenAPI нет.
- `request.method`, `request.path`, `request.headers` — параметры HTTP-запроса. path относительный, включает query-параметры. Адрес сервера задаёт потребитель.
- `request.body` — разобранный JSON. Его отсутствие означает отсутствие тела. Только для намеренно повреждённого JSON используется `request.bodyText`: это исходный текст, его нельзя повторно JSON-сериализовать.
- `response.status`, `response.headers`, `response.body` — ответ. При 204 body=null означает пустое HTTP-тело. В прочих ответах body содержит объект или массив.
- Значения заголовков — строки в HTTP-формате. Исключение `Set-Cookie` — массив отдельных строк заголовка; их нельзя объединять запятой. В частности, `X-Has-More` содержит строку true/false, а не JSON boolean.

Для mock-ответа потребитель берёт status, headers и body выбранного сценария. Списки сохраняют массив в теле; переход к следующей странице основан на `X-Next-Offset` или `X-Next-Cursor`. Эти заголовки отсутствуют на последней/пустой странице. ID сообщения и курсор остаются строками, включая 9007199254740993 и 9223372036854775807. Не преобразовывайте их в JavaScript Number.

`messages.page-latest` / `messages.page-earlier` содержат completed, pending и failed состояния; `messages.failed-history` показывает сохранённое состояние после HTTP-ошибки генерации. HTTP-ошибка использует ApiErrorResponse, а `message.error` остаётся nullable строкой состояния сообщения. Новые поля и потоковая выдача в API не добавлены: успешная отправка возвращает один полный JSON.

## Нормализация и безопасность

Действующие записи получены через настоящий HTTP-конвейер, контроллеры и Application services в TestServer. Хранилища, генератор и health-зависимости заменены серверными тестовыми реализациями. Планируемые примеры составлены из DTO и контрактов; они проверяются схемой, десериализацией в DTO и HTTP mock-транспортом. Планируемые примеры не являются записью работающего endpoint. Ни один из наборов не проверяет качество настоящих моделей или SQL.

Для воспроизводимости нормализованы только изменчивые значения: серверные UUID новых пользователя/диалога заменены фиксированными, timestamps — `2026-10-26T08:00:00Z`, срок сессионной cookie — синтетической датой. HTTP status, коды/поля ошибок, роли, форма JSON, строковые Int64, признаки страниц, обязательные заголовки и статусы сообщений берутся из реальных ответов. Даты в фикстурах не задают SLA, сроки хранения или реальную длительность обработки.

Токены и значения cookie заменены `fixture-csrf-token`, `fixture-csrf-cookie`, `fixture-session-cookie`. Они **не действуют на настоящем сервере**. Указанный fixture-only-password — синтетическое тестовое значение. Для живого API получают настоящую пару CSRF/cookie и сессию штатными auth-операциями. Не переносите нормализованные заголовки из фикстур в рабочий запрос и не используйте их как секреты окружения.

Бизнес-логика заглушек не реализована. Они зарегистрированы в серверной маршрутизации и опубликованы отдельно в /openapi/fixtures.json. Текущие роли и формат запросов — в [справочнике](../../../doc-reader/OpenApi/Api.md); старый planned-openapi.v1.json остаётся snapshot исходного BE-02. Имена моделей/файлов, fixture.* коды обработки и размеры в примерах синтетические, не требования ТЗ. Дополнительные SLA, OCR, AD и новые агенты не реализуются.

Потребитель может использовать файлы самостоятельно или включить режим фикстур backend и обращаться к зарегистрированным URL. 206 сценариев оставшихся заглушек проверяются настоящими контроллерами в TestServer по фактическому OpenAPI; запросы требуют настоящих cookie/CSRF. Примеры уже реализованных операций сохраняются как исторические данные контракта, их реальные маршруты больше не воспроизводят эти фикстуры. Фикстуры не образуют изменяемую базу и не выполняют задания. Вёрстка и frontend не менялись.

## Изменение фикстур

Обычный тест повторяет запросы и сравнивает нормализованные HTTP-ответы с сохранённым набором. Также проверяет все 19 operationId и тела по JSON Schema OpenAPI. Несоответствие приводит к падению теста; автоматической перезаписи в CI нет.

После согласованного изменения контракта можно явно перезаписать снимок:

```powershell
$env:GEO_AI_UPDATE_HTTP_FIXTURES = '1'
try {
    dotnet test doc-reader.Tests/doc-reader.Tests.csproj --filter FullyQualifiedName~HttpFixtureTests
    if ($LASTEXITCODE -ne 0) { throw 'HTTP fixture generation failed.' }
}
finally { Remove-Item Env:GEO_AI_UPDATE_HTTP_FIXTURES -ErrorAction SilentlyContinue }
dotnet test doc-reader.slnx
```

Переменная читается только тестом. После генерации проверьте diff `Fixtures/HTTP/current-api.json` и соответствующие DTO/OpenAPI. Отдельные JSON-примеры DTO и их проверки остаются в `Fixtures/DTO` и `DtoSerializationTests`.

Планируемый контракт обновляется отдельно, после изменения метаданных в API/OpenApi/PlannedApiContract.cs и примеров в PlannedHttpFixtures:

```powershell
$env:GEO_AI_UPDATE_PLANNED_CONTRACT = '1'
try {
    dotnet test doc-reader.Tests/doc-reader.Tests.csproj --filter FullyQualifiedName~Planned_contract_and_fixtures_are_complete
    if ($LASTEXITCODE -ne 0) { throw 'Planned contract generation failed.' }
}
finally { Remove-Item Env:GEO_AI_UPDATE_PLANNED_CONTRACT -ErrorAction SilentlyContinue }
dotnet test doc-reader.slnx
```

Это обновляет только Fixtures/HTTP/planned-openapi.v1.json и planned-api.json после проверок схем и покрытия. Без переменной тесты только сравнивают файлы. Изменение DTO/маршрута без обновления согласованного снимка приводит к ошибке теста. При реализации операции её переносят из planned в implemented вместе с фактическими HTTP-проверками и обновляют manifest; один и тот же маршрут/метод не должен иметь оба статуса.
