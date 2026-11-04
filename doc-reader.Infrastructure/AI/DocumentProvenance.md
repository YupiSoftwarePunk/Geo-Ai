# Точные источники: извлечение и индекс

04.11.2026. Первая часть доработки §§3.2, 5–6 полного ТЗ.
Этот шаг сохраняет координаты до Qdrant. Выдача точных ссылок через HTTP
и сохранение координат в истории — следующая подзадача; текущие DTO пока не менялись.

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

Следом: передать проверенные координаты через retrieval и ограничение контекста,
добавить HTTP-контракт точных фрагментов и хранение результатов в сообщениях.
Проверять старые/отозванные версии и унаследованные ссылки истории. Текстовые
цитаты LLM сами по себе не являются подтверждёнными ссылками: эта проверка ещё
не реализована. На текущем шаге frontend/HTTP-схемы, таблицы DOCX/XLSX и качество
ответов настоящей модели не меняются и не объявляются завершёнными.
