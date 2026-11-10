# BE-15: протокол проверки

Дата попытки: 10.11.2026. Ветка: `deniska.plotnikov/backend-dev`.

Результаты прогона после исправления устаревших ожиданий в тестах.

| Проверка | Команда | Фактический результат |
|---|---|---|
| Серверные тесты | `dotnet test doc-reader.Tests/doc-reader.Tests.csproj --configuration Release --no-restore --filter 'Category!=PostgreSQL' --verbosity minimal` | Повторный прогон: 957 пройдено, 0 ошибок, 0 пропусков. |
| Форматирование и анализаторы | `dotnet format doc-reader.slnx --verify-no-changes --no-restore --severity warn` | Успешно после исправления форматирования тестов. |
| PostgreSQL и Qdrant | `pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-database.ps1` | Финальный прогон: 218 пройдено, 0 ошибок, 0 пропусков на временных PostgreSQL и Qdrant; embedding-модель синтетическая. Несовместимая размерность проверена на настоящей коллекции Qdrant. |
| Профиль и шлюз TEI | `python scripts/test-embedding-deployment.py` | 20 пройдено; используются синтетические данные и конфигурация Compose, не целевой TEI. |
| Реальный embedding runtime | `pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-models.ps1` | Успешно: локальные Ollama `nomic-embed-text:latest` и `qwen3.5:4b`, реальный Qdrant и временный PostgreSQL. Синтетический документ проиндексирован; ответ содержал проверяемый факт и ссылку на файл. `nomic-embed-text` вернула вектор из 768 значений, коллекция настроена на 768. |

При отсутствии Qdrant устаревшие точки могут физически оставаться в индексе до успешной повторной обработки. PostgreSQL и Qdrant не объединены общей транзакцией. Проверять не только наличие ошибки, но и успешную очистку после восстановления Qdrant.

Использованная локальная ревизия `nomic-embed-text:latest`: SHA-256 `0a109f422b47e3a30ba2b10eca18548e944e8a23073ee3f3e947efcf3c45e59f`. Это проверка Ollama, а не целевого TEI из DO-03; тот на сервере отдельно не запускался. Повторная обработка неизменённого и изменённого документа через worker прошла в интеграционном наборе.

Для целевого сервера подготовлен `bash scripts/verify-tei-backend.sh /absolute/path/to/server.env`: проверка сети backend, доступа к шлюзу и фактической размерности. На момент проверки пользователь подтвердил, что целевой сервер недоступен; прогон и реальная индексация через TEI ещё не проводились.
