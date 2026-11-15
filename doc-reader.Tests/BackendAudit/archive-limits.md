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

Это не завершает весь этап P0. До архивной проверки файл уже читается в память;
при отсутствии настроенного ограничения размера исходника этот путь остаётся
неограниченным. Лимиты prompt, других форматов, экспорта и остальные пункты
плана также требуют отдельной работы и проверки на целевом оборудовании.
