# BE-27: сценарии приёмки backend

Этот файл фиксирует подготовленные проверки, а не результат их запуска. Все команды выполняются из корня репозитория. Результат нужно приложить к карточке после фактического прогона.

```powershell
dotnet test doc-reader.Tests/doc-reader.Tests.csproj --no-restore --filter "FullyQualifiedName~DependencyHealthTests|FullyQualifiedName~HealthAndRequestDiagnosticsTests|FullyQualifiedName~SystemAdministrationTests|FullyQualifiedName~HttpFixtureTests"
pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-database.ps1
```

Вторая команда требует запущенного Docker и использует временные PostgreSQL и Qdrant. Она включает PostgreSQL-сценарии; по одному обычному запуску `dotnet test` нельзя заключить, что интеграционные тесты были выполнены, поскольку при отсутствии тестовой БД они могут быть пропущены.

| Критерий | Сценарии | Фактический результат |
|---|---|---|
| Недоступная зависимость не задерживает health бесконечно | `RegisteredChecksRespectTimeoutAndLiveDoesNotCallDependencies`, `ReadinessDeadlineReturns503WhenAProbeIgnoresCancellation`, `AdministrativeStatusReturns503WhenQueueDiagnosticsStall` | Не запускались в этом изменении |
| Неверные лимиты не меняют настройки | `SettingsRejectMissingInvalidAndUnknownFields`, `SettingsPersistApplyToDownloadsAndProtectRollback`, `AuditFailureRollsBackSettingsAndRoleIsRechecked` | Не запускались в этом изменении |
| Непривилегированный пользователь не получает детали и не изменяет лимиты | `ReadinessMapsStatusAndHidesSensitiveDiagnostics`, `AllThreeOperationsRequireSystemAdmin`, `OrdinaryUserCannotReadOrChangePersistedLimits` | Не запускались в этом изменении |

Прогон пользователя до исправления защитных миграций: фильтрованный `dotnet test` — 45 успешно, 10 PostgreSQL-сценариев пропущены; `smoke-database.ps1` — 245 успешно, 4 ошибки, пропусков нет. Четыре ошибки связаны с SQLSTATE защитного отката миграций. После изменения миграций и подготовки фикстур повторный прогон ещё необходим; приведённые результаты не подтверждают исправление.

`queue` проверяет таблицу и недавний heartbeat локального worker, но сам heartbeat не доказывает успешную обработку документа. Тайм-аут ограничивает ожидание ответа; сторонняя операция, игнорирующая отмену, может продолжить выполняться после ответа. Проверки используют синтетические зависимости и не подтверждают состояние целевой среды или настоящей модели.


Дополнительные целевые проверки настроенной модели и worker:

```powershell
dotnet test doc-reader.Tests/doc-reader.Tests.csproj --no-restore --filter "FullyQualifiedName~ConfiguredModelProbeRequiresTheSpecificModel|FullyQualifiedName~RegisteredOllamaProbeChecksConfiguredModelInsteadOfRuntimeOnly|FullyQualifiedName~RegisteredOpenAiProbeChecksConfiguredModelIdentifier|FullyQualifiedName~WorkerHeartbeatRequiresProgressAndClearsOnStop"
pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-database.ps1
```

PostgreSQL-прогон включает `QueueWorkerHeartbeatTracksActualWorkerLifecycle` (в том числе выполнение задания с синтетическим индексом) и сценарии обработки/восстановления заданий. Проверка модели обращается к каталогу провайдера; наличие записи ещё не доказывает успешную генерацию. Целевую модель и реальную инфраструктуру необходимо проверить отдельно. Эти новые проверки в данном изменении не запускались.

При наличии установленного окружения с Ollama и Qdrant полный opt-in прогон с настоящей моделью: `pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-models.ps1`. Его параметры `ServiceContainer` и `ChatModel` необходимо выбрать для конкретной среды. Если окружение недоступно, такой прогон не считается выполненным.
