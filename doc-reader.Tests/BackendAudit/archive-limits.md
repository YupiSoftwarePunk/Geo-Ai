# Аудит: ограничения Office-архивов

Срез 15.11.2026. Для активного пути извлечения DOCX/XLSX/PPTX добавлены
проверки количества элементов ZIP, фактически распакованных байтов и глубины XML;
DTD запрещены, Open XML SDK получает предел размера части. Без трёх явно
заданных `DOCUMENT_ARCHIVE_MAX_*` обработка этих форматов возвращает
`ConfigurationMissing` до распаковки. Числа в тестовых фикстурах относятся
только к синтетическим данным и не являются производственными настройками.

Фактические проверки:

```powershell
dotnet test doc-reader.Tests/doc-reader.Tests.csproj --no-restore -m:1 --filter 'FullyQualifiedName~DocumentArchiveGuardTests|FullyQualifiedName~WordDocumentExtractorTests|FullyQualifiedName~DocumentExtractionIntegrationTests|FullyQualifiedName~XlsxSpreadsheetExtractorTests|FullyQualifiedName~DocumentTableExtractionTests' --logger 'trx;LogFileName=audit-ooxml-target.trx' --verbosity minimal
dotnet test doc-reader.Tests/doc-reader.Tests.csproj --no-restore --no-build -m:1 --filter 'Category!=PostgreSQL&Category!=BE30Runtime' --logger 'trx;LogFileName=audit-ooxml-final.trx' --verbosity minimal
pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-database.ps1
dotnet format doc-reader.slnx --no-restore --verify-no-changes --severity warn
```

Целевой набор: 56/56. Серверный набор без PostgreSQL и модельного пилота:
1128/1128. Временные PostgreSQL/Qdrant: 266/266. Пропусков нет; генератор в
интеграционных тестах синтетический. Проверка форматирования завершилась с
кодом 0.

## Пути чтения после доработки

Регистрация, обновление и фоновые задания получают исходник через
`DocumentContentReader`, включая CLI. `DocumentFileBytes` требует
`MaxFileSizeBytes` и сверяет накопленный объём при чтении. Хэширование для
геочерновика использует тот же счётчик без загрузки всего файла.

| Формат | Что материализуется | Где применяется предел |
| --- | --- | --- |
| PDF | Исходник и объекты страницы PdfPig | Байты файла, страницы и глубина PdfPig, текст и число сегментов |
| DOCX | Исходник и части документа Open XML | ZIP и XML до SDK, итеративный обход таблиц, накопленный текст |
| XLSX | Исходник, части Open XML, общие строки и снимок таблиц | ZIP и XML до SDK, листы, строки, столбцы и ячейки, запись UTF-8 снимка |
| PPTX | Исходник и XML частей слайдов | ZIP и XML до SDK, накопленный текст слайдов |
| RTF | Исходник, декодированный текст и результат | Байты файла, группы включая пропускаемые, накопленный текст |
| CSV | Исходник и декодированный текст. При включённом разборе также строки и ячейки | Байты файла, отдельные лимиты таблицы и снимка при структурном разборе, накопленные сегменты и фрагменты |
| Версии файлов | Архивная запись `bytea` | Проверка размера при запросе PostgreSQL. Перед выдачей проверяются SHA-256 и актуальный ACL |
| Экспорт чата | Выбранные сообщения и итоговый UTF-8 буфер | Ограничение строк и объёма в PostgreSQL, затем измерение итоговых байтов при формировании |

Для PDF и Office отдельно предусмотрен Linux-контейнер обработчика с
действующими пределами cgroup v2. При
`DOCUMENT_REQUIRE_ISOLATED_PDF_OFFICE=true` обработка внутри backend запрещена.
Развёртывание и испытания на целевой Ubuntu/NAS остаются открытыми.

Повторная проверка после доработки: 1161 тест backend и 271 тест с временными
PostgreSQL/Qdrant. Оба набора выполнены полностью, без ошибок и пропусков.
В локальной Windows-сборке копии текстовых фикстур приведены к LF и сверены
с SHA-256 из манифеста корпуса. Модель в интеграционных тестах синтетическая.

Локальная проверка изоляции: 64 целевых .NET-теста прошли без ошибок и
пропусков. В Docker проверены PDF, DOCX, XLSX и PPTX, отказ при несовпадении
лимитов cgroup, остановка по тайм-ауту без частичного ответа и успешное
извлечение после перезапуска. Полный локальный набор backend прошёл 1172 теста
из 1173. Ошибка снимка `planned-openapi.v1.json` воспроизводится на
исходном коммите `c364dd9`.
