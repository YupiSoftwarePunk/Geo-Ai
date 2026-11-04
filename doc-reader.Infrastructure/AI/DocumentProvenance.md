# Точные источники: индекс, ответы и история

04.11.2026. Первая часть доработки §§3.2, 5–6 полного ТЗ.
Первый этап сохранил координаты до Qdrant. Второй этап, 04.11.2026, проводит их
через retrieval/ограничение контекста в HTTP и сохранённую историю; см. раздел ниже.

## Цепочка данных

- Domain.DocumentFragment сохраняет прежние поля и единый CreateId. Формула ID
  прежняя: document ID, extraction key, ordinal, SHA-256 → Guid. Изменений схемы
  БД/миграций нет; существующие ID не перенумеровываются.
- Application.SourceFragment — внутренние Text/Ordinal/FragmentId/Page/Section.
  SourceDocument передаёт эти объекты вместо списка строк, а также ExtractionKey
  и ModifiedAtUtc. Это модель Application, не HTTP DTO и не ссылка для клиента.
- DocumentContentSnapshot.ApplyTo использует ту же формулу ID, что каталог.
  FileDocumentLibrary после проверки файла читает актуальные фрагменты каталога:
  сохраняет их настоящие ID, включая исторические, а не вычисляет их заново.
  Для старого документа без ExtractionKey координаты берутся из извлечения,
  FragmentId остаётся неизвестным. Дата берётся из каталога, чтобы worker и чтение
  файла использовали одно значение после хранения в PostgreSQL.
- EfDocumentProcessingStore.ReadWorkAsync читает ID/ordinal/page/section из
  актуальных сохранённых фрагментов. Проверки claim/hash/extraction/доступа сохранены.
- RagPipeline пишет координаты в payload каждого индексированного фрагмента.
  Отрицательные/повторные ordinal, неположительные page и пустой Guid fragment ID
  отклоняются до embedding/upsert. Порядок и реальные ordinal не выдумываются.

| Qdrant payload | Содержание |
|---|---|
| chunk_id | UUID конкретной точки: document_key + ordinal; совпадает с point ID |
| fragment_id | ID фрагмента каталога, если известен |
| fragment_ordinal | Исходный ordinal, начиная с 0 при штатном извлечении |
| page | Реальный номер страницы, начиная с 1; отсутствует, если неизвестен |
| section | Раздел/лист из извлечения; отсутствует, если неизвестен |
| document_id | ID зарегистрированного документа, если известен |
| content_hash / extraction_key | Версии файла/извлечения, если известны |
| modified_at_utc | Известная дата изменения в round-trip формате |
| provenance_version | Версия формата payload: 1 |

text/source/document_identity/document_key сохраняются. Для обычного текста
без координат не подставляются page=1 или фиктивный раздел/ID каталога. chunk_id
остаётся доступен и для старых внутренних источников без регистрации.

## Версия индекса и обновление

Document key и cache корпуса включают provenance-v1 и хэш типизированных фрагментов
с координатами, extraction key и датой. Изменение координат при прежнем тексте
инвалидирует cache; старый payload без метаданных не выбирается как новая версия.
FragmentId каталога и ChunkId Qdrant — разные идентификаторы: последний также
зависит от версии доступа/индекса. Версия не выдаёт дополнительные права.

После установки обновления требуется перестроить существующие индексы штатным
refresh/index worker или первым разрешённым RAG-запросом. Механизм upsert-then-delete
удаляет старые ключи того же document_identity после записи новой версии.
Сам код этого шага рабочую коллекцию не очищает и принудительно не переиндексирует.
При старой/недоступной версии сохраняется безопасный отказ; обойти ACL нельзя.

## Проверки и граница результата

DocumentProvenanceIndexTests проверяют настоящий PDF с двумя страницами → reader
→ FileDocumentLibrary, совпадение ID с каталогом, Qdrant upsert payload,
стабильность chunk ID, неизвестные координаты, изменение ключа/cache по метаданным
и отказ на некорректных ordinal/page. Embedding/runtime синтетические.
PostgresDocumentProcessingTests.WorkerReadsStoredFragmentCoordinatesAndPersistsThemInQdrant
проверяет реальный PostgreSQL → ReadWorkAsync → реальный Qdrant payload.

```powershell
dotnet test doc-reader.Tests/doc-reader.Tests.csproj --no-restore --filter 'Category!=PostgreSQL' --logger 'trx;LogFileName=rag-provenance-index.trx'
pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-database.ps1
dotnet format doc-reader.slnx --no-restore --verify-no-changes --severity warn
git diff --check
```

Фактический результат 04.11.2026 после окончательных изменений: 793/793 обычных
теста и 178/178 PostgreSQL/Qdrant успешно, без пропусков. Сборки Debug/Release,
форматирование/анализаторы и git diff --check — успешно. В интеграционном прогоне
обновлён устаревший synthetic model: он ещё читал system вместо безопасного user
контекста после предыдущей подзадачи; финальный повтор прошёл полностью.
Проверки выполнялись вне Windows sandbox. PostgreSQL/Qdrant временные, модель
синтетическая; тестовые сервисы остановлены в finally. TRX сохраняются в
игнорируемом doc-reader.Tests/TestResults. Рабочий контейнер не пересобирался.

## Этап 2: retrieval, HTTP и сохранение

Согласованное решение Дениса: после изменения версии файла/извлечения координаты
не выдаются как актуальные. Ссылка на текущий документ сохраняется, fragments пуст.
Старые сообщения без координат также получают [].

Retrieval проверяет document_key, ID точки, ordinal и текст против текущего
авторизованного SourceDocument. Page/section/fragment ID берутся из этой версии,
а не из ответа LLM или непроверенного payload. Недостающие метаданные новой версии
зарегистрированного документа считаются ошибкой индекса.

ConversationContextBuilder добавляет chunkId/page/section в недоверенные данные,
учитывает их в бюджете и экранирует вместе с текстом. В результат попадают только
включённые фрагменты; isTruncated отмечает обрезку. Отброшенный из-за лимита
фрагмент не становится HTTP-источником. Нет источников — нет координат.

DocumentLinks проверяет документ/версию/координаты перед сохранением. Поле
documentLinks[].fragments выдаётся у query, обычного/потокового и агентного чата.
DTO — Application/DTO/Documents, доменная DocumentFragmentReference — Domain/Entities.
В них нет текста документа, пути, credentials или URL модели. URL скачивания
создаёт прежний API filter. SourceDocumentReader обеспечивает одинаковую загрузку
обычного и агентного RAG; проверки агента/документа/истории остаются независимыми.

Миграция 20261104093046_MessageFragmentProvenance добавляет chat_messages.SourceFragments:
jsonb, NOT NULL, default [], CHECK массива. Converter/value comparer находятся
в Infrastructure; Domain не зависит от JSON/EF. Координаты сохраняются в той же
записи/SaveChanges, что ответ и completed; при ошибке очищаются. Унаследованные
зависимости follow-up защищены как прежде, но координаты без нового retrieval
не приписываются. Повтор Idempotency-Key читает сохранённый ответ.

История читает координаты сообщения и текущие разрешённые метаданные без повторного
чтения файла/Qdrant. При несовпадении hash/extraction координаты скрыты, при отзыве
доступа действует прежний отказ. JSON координат не предоставляет права. Примеры DTO
и сохранённая OpenAPI-схема обновлены. Данные старой истории не переинтерпретируются.

Up сохраняет старые сообщения с пустым массивом, повтор не меняет данные. Down
отказывается удалять непустые координаты (23514). Многошаговый downgrade может
откатить пустую новую миграцию до отказа старой; до запуска текущего API нужно
восстановить текущую схему. Автоматического удаления координат нет. Рабочая БД
не менялась: миграция применяется штатно при старте обновлённого backend.

DocumentProvenanceResponseTests: бюджет/обрезка, чужая/неверная версия, HTTP
query/chat/NDJSON и настоящий агентный загрузчик, история, смена версии и отзыв.
PostgresMessageProvenanceTests: обновление старой схемы, повтор применения,
чтение через новые DbContext и защита downgrade. Старые схемы тесты заполняют
историческими колонками отдельным helper, не текущей EF-моделью с новой колонкой.
Опубликованные миграции не менялись.

```powershell
dotnet test doc-reader.Tests/doc-reader.Tests.csproj --no-restore --filter 'Category!=PostgreSQL' --logger 'trx;LogFileName=rag-provenance-response.trx'
pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-database.ps1
dotnet format doc-reader.slnx --no-restore --verify-no-changes --severity warn
```

Это происхождение контекста, не подтверждение каждого утверждения/цитаты LLM.
Проверка цитат, качества реальной модели и противоречий остаётся отдельной работой.
Таблицы DOCX/XLSX и frontend здесь не менялись.

Финальный протокол этапа 2, 04.11.2026: 799/799 обычных тестов и 179/179
PostgreSQL/Qdrant прошли без пропусков; сборки Debug/Release и dotnet format
с анализаторами — успешно. ArchitectureTests подтвердил соответствие snapshot
и последовательность 13 миграций. OpenAPI snapshot обновлён штатным генератором
GEO_AI_UPDATE_PLANNED_CONTRACT, затем проверен в общем прогоне. Изменённые
исторические тесты теперь используют прежние колонки и сравнивают прежние данные
отдельно от новой пустой колонки. TRX: rag-provenance-response.trx и
postgres-migrations.trx в игнорируемом TestResults. Настоящая модель не запускалась;
PostgreSQL/Qdrant — временные контейнеры, рабочая БД/контейнер не обновлялись.
