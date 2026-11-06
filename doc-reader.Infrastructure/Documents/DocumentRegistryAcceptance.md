# BE-10: итоговая приёмка серверной реализации

06.11.2026. Ветка deniska.plotnikov/backend-dev. Сверены исходники, HTTP-контракты
и сценарии шагов 1–5; новые production-изменения на шаге 6 не выполнялись.

## Матрица шести пунктов карточки

| Пункт | Реализация / проверочное доказательство | Вывод |
|---|---|---|
| Загрузка/регистрация и скачивание с лимитами и защитой пути | DocumentFileCatalog → DocumentRegistrationService → реестр; DocumentDownloadService; DocumentFileCatalogTests, DocumentStorageDiagnosticsTests, DocumentReadPathRaceTests | Реализована регистрация существующего серверного файла; upload не добавлен. Лимит задаётся MaxFileSizeBytes, защита рассчитана на доверенный корень |
| Исходник только после ACL | DocumentDownloadService валидирует текущие права до/после I/O и ContentHash; PostgresDocumentDownloadTests (пять ролей), DocumentDownloadTests | Пройдено; admin не получает автоматического чтения, отзыв/смена версии не возвращают файл |
| Имя, путь/ID, формат, размер, дата, владелец, версия/хэш, ACL, статус | Document, DocumentContentSnapshot, DocumentResponse/DocumentAdministrationResponse; RegistrationPersistsSnapshotAclSourcesAndAuditWithoutIndexingAndRejectsDuplicate | Пройдено для зарегистрированного snapshot. Публично UUID вместо пути; ContentHash вместо выдуманного номера редакции; статус последнего задания |
| Неподдерживаемый формат, большой файл, недоступный NAS | Каталог фильтрует расширения; invalid_source_file; 413/document_too_large; 503/service_unavailable. DocumentFileHttpTests, DocumentRegistrationHttpTests, DocumentStorageDiagnosticsTests | Пройдено на локальном файловом адаптере; настоящий NAS не испытывался |
| Отключение, удаление индекса, удаление исходника | DisableRemoveIndexAndEnableHaveDistinctEffectsWithoutDeletingSource; FailedIndexDeletionDoesNotReportSuccessAndCanBeRetried | Пройдено для первых двух операций. Физическое удаление исходника отсутствует в API и явно отделено как политика NAS; Qdrant не backup |
| Повтор регистрации: тот же файл / новая версия | ChangedContentRequiresRefreshAndCannotReplaceIdentityOrAssignments; TwoConcurrentRegistrationsCreateOnlyOneDocument | Пройдено: тот же путь/хэш → document_already_registered; другой хэш → document_version_changed, применение через refresh с сохранением UUID/ACL |

Неподдерживаемый файл невозможно выбрать в серверном каталоге. Произвольный путь
не является sourceFileId и даёт 400/invalid_source_file, без эха пути. Это текущий
контракт выбора, не endpoint загрузки байтов с отдельным unsupported_format.
Неверный Content-Type HTTP — другая ошибка, не диагностика формата файла.

## Зафиксированные границы

- Backend регистрирует файлы уже смонтированного DOCUMENT_ROOT. Multipart upload
  не включён автоматически: формулировка «загрузка/регистрация» реализована вторым
  способом. Физическое удаление NAS-файла не предоставлено ни user, ни admin.
- MaxFileSizeBytes — существующий параметр. В тестах проверены точная граница и
  превышение по байтам. null означает отсутствие установленного лимита. Для
  эксплуатационной приёмки нужно согласовать/выставить значение; в этом шаге
  значение не выдумывается и рабочие настройки не меняются.
- У legacy-метаданных возможны null; новый snapshot сохраняет реальные сведения.
  version=null не заменяется AccessVersion: версия содержимого определяется хэшем,
  ExtractionKey относится к извлечению, AccessVersion — к инвалидации доступа.
- Отключение закрывает чтение, но не стирает файл/векторы. DELETE index оставляет
  документ активным, если он был активен; worker/RAG впоследствии может построить
  индекс заново. Для запрета выдачи сначала отключить документ.
- Статус последнего задания не является live-проверкой Qdrant. Сбой удаления индекса
  не пишет ложный index_removed; PostgreSQL и Qdrant не общая транзакция.
- Проверки пути до/после I/O и запрет ссылок не исключают кратковременную подмену
  между проверками, hard links/bind mounts и действия привилегированного писателя.
  Нужен доверенный корень и ограничение записи/изменения структуры NAS (DO-06).
  Для недоверенного writable NAS потребуется handle-based адаптер под целевую ОС.
- Настоящий SMB/NFS/NAS, read-only mount, его учётные данные и backup/restore в этом
  прогоне не проверялись. Локальные ошибки не выдаются за приёмку DO-06.

## Передача на ревью

Серверные пункты реализованы и проверяются в указанном контракте. Пункты можно
отмечать по матрице после ревью с сохранением этих границ. Безусловное закрытие
всей карточки с обещанием безопасной работы на любом NAS не подтверждено: следует
проверить зависимость DO-06, утвердить лимит и условия доверенного монтирования.
Если они приняты в связанной карточке, дополнительного HTTP upload/удаления файла
для текущего согласованного объёма BE-10 не требуется. Внешняя доска не менялась.


## Фактический протокол шага 6

Повторная приёмка 06.11.2026: 842/842 обычных и 191/191 PostgreSQL/Qdrant-тестов,
без пропусков. Debug/Release сборки, OpenAPI/DTO/snapshot, форматирование и
анализаторы — успешно. Интеграционные службы временные, модель синтетическая;
рабочая БД и контейнеры не менялись. Новые тесты/production-код в шаге 6 не добавлялись.

```powershell
dotnet test doc-reader.Tests/doc-reader.Tests.csproj --no-restore --filter 'Category!=PostgreSQL' --logger 'trx;LogFileName=be10-acceptance.trx' --verbosity quiet
pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-database.ps1
dotnet format doc-reader.slnx --no-restore --verify-no-changes --severity warn
git diff --check
```

TRX be10-acceptance.trx и postgres-migrations.trx — в игнорируемом
doc-reader.Tests/TestResults. Этот документ и DocumentRegistryPlan.md являются
передаваемым протоколом; отчёты не содержат рабочих секретов. Server CI не является
проверкой доступности развёрнутого сервера или NAS.
