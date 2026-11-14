# BE-06: карта HTTP-доступа

Текущий срез BE-06. Роль ограничивает действие; объектные проверки перечислены отдельно. Фикстуры возвращают только синтетические данные и не доказывают объектную авторизацию. Все изменяющие операции требуют CSRF. При AUTH_REQUIRE_HTTPS=true защищённые операции и auth требуют HTTPS.

| Метод | Маршрут | Статус | Роли | Объектная граница |
|---|---|---|---|---|
| DELETE | `/api/admin/agents/{agentId}` | real | admin | Admin; версия принадлежит указанному агенту; изменения с аудитом, удаление только без диалогов |
| DELETE | `/api/admin/documents/{documentId}/index` | real | knowledge_admin, admin | Admin / knowledge_admin всех источников; refresh требует назначения выбранного источника; версия документа, worker и индекс проверяют актуальные права |
| DELETE | `/api/admin/documents/{documentId}/source` | real | knowledge_admin, admin | Admin / knowledge_admin всех источников; refresh требует назначения выбранного источника; версия документа, worker и индекс проверяют актуальные права |
| DELETE | `/api/admin/groups/{groupId}` | real | admin | Admin; валидация объектов и атомарный аудит |
| DELETE | `/api/admin/knowledge-sources/{sourceId}` | real | admin | Роль и текущий ACL до пагинации; метаданные не меняют назначения; создание/ACL/удаление только admin; аудит изменений |
| DELETE | `/api/agent-chats/{chatId}` | real | user, department_head, knowledge_admin, admin | Владелец и актуальные ACL/подразделения агента; экспорт дополнительно проверяет документы всей истории |
| DELETE | `/api/chats/{chatId}` | real | user, department_head, knowledge_admin, admin | Владелец; документы истории проверяются отдельно |
| DELETE | `/api/users/{userId}` | real | admin | Admin; история только своя, документы истории проверяются отдельно |
| GET | `/` | real | Без сессии | Нет пользовательского содержимого |
| GET | `/api/admin/agents/{agentId}/departments` | real | admin | Admin; валидация объектов и атомарный аудит |
| GET | `/api/admin/agents/{agentId}/versions/{versionId}` | real | admin | Admin; версия принадлежит указанному агенту; изменения с аудитом, удаление только без диалогов |
| GET | `/api/admin/agents/{agentId}/versions` | real | admin | Admin; версия принадлежит указанному агенту; изменения с аудитом, удаление только без диалогов |
| GET | `/api/admin/agents/{agentId}` | real | admin | Admin; версия принадлежит указанному агенту; изменения с аудитом, удаление только без диалогов |
| GET | `/api/admin/agents` | real | admin | Admin; версия принадлежит указанному агенту; изменения с аудитом, удаление только без диалогов |
| GET | `/api/admin/audit-events/{eventId}` | real | admin, auditor | Текущий ACL события до пагинации; авторство/admin не дают чтение; изменение назначений только admin |
| GET | `/api/admin/audit-events` | real | admin, auditor | Текущий ACL события до пагинации; авторство/admin не дают чтение; изменение назначений только admin |
| GET | `/api/admin/departments` | real | admin | Admin; валидация объектов и атомарный аудит |
| GET | `/api/admin/document-files` | real | admin | Admin; только метаданные файлов внутри DOCUMENT_ROOT; непрозрачные ссылки не предоставляют право чтения |
| GET | `/api/admin/documents/{documentId}/departments` | real | admin | Admin; валидация объектов и атомарный аудит |
| GET | `/api/admin/documents/{documentId}/status` | real | knowledge_admin, admin | Admin / knowledge_admin всех источников; задания доступны при назначении источника |
| GET | `/api/admin/documents/{documentId}/versions` | real | knowledge_admin, admin | Admin / knowledge_admin всех источников; задания доступны при назначении источника |
| GET | `/api/admin/documents/{documentId}` | real | knowledge_admin, admin | Метаданные: admin все документы; knowledge_admin все источники документа назначены; содержимое проверяется отдельно |
| GET | `/api/admin/documents` | real | knowledge_admin, admin | Метаданные: admin все документы; knowledge_admin все источники документа назначены; содержимое проверяется отдельно |
| GET | `/api/admin/groups/{groupId}` | real | admin | Admin; валидация объектов и атомарный аудит |
| GET | `/api/admin/groups` | real | admin | Admin; валидация объектов и атомарный аудит |
| GET | `/api/admin/knowledge-sources/{sourceId}/departments` | real | admin | Admin; валидация объектов и атомарный аудит |
| GET | `/api/admin/knowledge-sources/{sourceId}` | real | knowledge_admin, admin | Роль и текущий ACL до пагинации; метаданные не меняют назначения; создание/ACL/удаление только admin; аудит изменений |
| GET | `/api/admin/knowledge-sources` | real | knowledge_admin, admin | Роль и текущий ACL до пагинации; метаданные не меняют назначения; создание/ACL/удаление только admin; аудит изменений |
| GET | `/api/admin/roles` | real | admin | Admin; чтение справочника ролей без изменения полномочий |
| GET | `/api/admin/settings` | real | admin | Только admin; актуальная роль, singleton настроек, атомарное сохранение и аудит |
| GET | `/api/admin/status` | real | admin | Только admin; повторная проверка роли, безопасные health-статусы и реальные счётчики очереди |
| GET | `/api/admin/users/{userId}/departments` | real | admin | Admin; валидация объектов и атомарный аудит |
| GET | `/api/agent-chats/{chatId}/export` | real | user, department_head, knowledge_admin, admin | Владелец и актуальные ACL/подразделения агента; экспорт дополнительно проверяет документы всей истории |
| GET | `/api/agent-chats/{chatId}/messages` | real | user, department_head, knowledge_admin, admin | Владелец, живая сессия/роль, текущий ACL/область агента, закреплённая версия и её источники; повторная проверка документов |
| GET | `/api/agent-chats/{chatId}` | real | user, department_head, knowledge_admin, admin | Владелец и актуальные ACL/подразделения агента; экспорт дополнительно проверяет документы всей истории |
| GET | `/api/agent-chats` | real | user, department_head, knowledge_admin, admin | Владелец и актуальные ACL/подразделения агента; экспорт дополнительно проверяет документы всей истории |
| GET | `/api/agents/{agentId}` | real | user, department_head, knowledge_admin, admin | Последняя активная версия, актуальный ACL и подразделения; фильтрация до пагинации |
| GET | `/api/agents` | real | user, department_head, knowledge_admin, admin | Последняя активная версия, актуальный ACL и подразделения; фильтрация до пагинации |
| GET | `/api/auth/csrf` | real | Без сессии | Учётная запись / действующая сессия |
| GET | `/api/auth/me` | real | user, department_head, knowledge_admin, admin, auditor | Учётная запись / действующая сессия |
| GET | `/api/chats/{chatId}/messages` | real | user, department_head, knowledge_admin, admin | Владелец; документы истории проверяются отдельно |
| GET | `/api/chats/{chatId}` | real | user, department_head, knowledge_admin, admin | Владелец; документы истории проверяются отдельно |
| GET | `/api/chats` | real | user, department_head, knowledge_admin, admin | Владелец; документы истории проверяются отдельно |
| GET | `/api/documents/{documentId}/download` | real | user, department_head, knowledge_admin, admin | ACL / владение, включённость и подразделения до/после чтения; хэш снимка файла |
| GET | `/api/documents/{documentId}/versions/{contentHash}/download` | real | user, department_head, knowledge_admin, admin | ACL / владение, включённость и подразделения до/после чтения; хэш снимка файла |
| GET | `/api/documents/{documentId}` | real | user, department_head, knowledge_admin, admin | Актуальный ACL / владение, включённый документ, границы подразделений; фильтрация до пагинации |
| GET | `/api/documents` | real | user, department_head, knowledge_admin, admin | Актуальный ACL / владение, включённый документ, границы подразделений; фильтрация до пагинации |
| GET | `/api/jobs/{jobId}` | real | knowledge_admin, admin | Admin/knowledge_admin и актуальный ACL источника; текущая связь документа; фильтрация до пагинации; постановка/повтор с аудитом |
| GET | `/api/jobs` | real | knowledge_admin, admin | Admin/knowledge_admin и актуальный ACL источника; текущая связь документа; фильтрация до пагинации; постановка/повтор с аудитом |
| GET | `/api/users/{userId}/chats/{chatId}/messages` | real | admin | Admin; история только своя, документы истории проверяются отдельно |
| GET | `/api/users/{userId}/chats` | real | admin | Admin; история только своя, документы истории проверяются отдельно |
| GET | `/api/users` | real | admin | Admin; история только своя, документы истории проверяются отдельно |
| GET | `/health/live` | real | Без сессии | Нет пользовательского содержимого |
| GET | `/health/ready` | real | Без сессии | Нет пользовательского содержимого |
| PATCH | `/api/agent-chats/{chatId}` | real | user, department_head, knowledge_admin, admin | Владелец и актуальные ACL/подразделения агента; экспорт дополнительно проверяет документы всей истории |
| PATCH | `/api/chats/{chatId}` | real | user, department_head, knowledge_admin, admin | Владелец; документы истории проверяются отдельно |
| POST | `/api/admin/agents/profiles/{profile}` | real | admin | Admin; версия принадлежит указанному агенту; изменения с аудитом, удаление только без диалогов |
| POST | `/api/admin/agents` | real | admin | Admin; версия принадлежит указанному агенту; изменения с аудитом, удаление только без диалогов |
| POST | `/api/admin/departments` | real | admin | Admin; валидация объектов и атомарный аудит |
| POST | `/api/admin/documents/{documentId}/clear-index` | real | knowledge_admin, admin | Admin / knowledge_admin всех источников; refresh требует назначения выбранного источника; версия документа, worker и индекс проверяют актуальные права |
| POST | `/api/admin/documents/{documentId}/refresh` | real | knowledge_admin, admin | Admin / knowledge_admin всех источников; refresh требует назначения выбранного источника; версия документа, worker и индекс проверяют актуальные права |
| POST | `/api/admin/documents/{documentId}/retry` | real | knowledge_admin, admin | Admin / knowledge_admin всех источников; задания доступны при назначении источника |
| POST | `/api/admin/documents` | real | admin | Admin; защищённый выбор файла, снимок содержимого, атомарные документ/фрагменты/ACL/источники и аудит |
| POST | `/api/admin/groups` | real | admin | Admin; валидация объектов и атомарный аудит |
| POST | `/api/admin/jobs/retry` | real | knowledge_admin, admin | Admin/knowledge_admin и актуальный ACL источника; текущая связь документа; фильтрация до пагинации; постановка/повтор с аудитом |
| POST | `/api/admin/jobs` | real | knowledge_admin, admin | Admin/knowledge_admin и актуальный ACL источника; текущая связь документа; фильтрация до пагинации; постановка/повтор с аудитом |
| POST | `/api/admin/knowledge-sources` | real | admin | Роль и текущий ACL до пагинации; метаданные не меняют назначения; создание/ACL/удаление только admin; аудит изменений |
| POST | `/api/agent-chats/{chatId}/geological-drafts` | real | user, department_head, knowledge_admin, admin | Владелец диалога, действующее назначение агента и ACL выбранных документов; версия и права повторно проверяются; расчёт требует разрешённый инструмент |
| POST | `/api/agent-chats/{chatId}/messages` | real | user, department_head, knowledge_admin, admin | Владелец, живая сессия/роль, текущий ACL/область агента, закреплённая версия и её источники; повторная проверка документов |
| POST | `/api/agent-chats/{chatId}/tools/{toolName}` | real | user, department_head, knowledge_admin, admin | Владелец, живая сессия и актуальное назначение агента; разрешённый инструмент в закреплённой и текущей версии; подтверждение пользователя |
| POST | `/api/agent-chats` | real | user, department_head, knowledge_admin, admin | Создание для текущего пользователя: ACL и область активного агента; атомарная привязка версии |
| POST | `/api/auth/login` | real | Без сессии | Учётная запись / действующая сессия |
| POST | `/api/auth/logout` | real | user, department_head, knowledge_admin, admin, auditor | Учётная запись / действующая сессия |
| POST | `/api/chats/{chatId}/messages` | real | user, department_head, knowledge_admin, admin | Владелец; живая сессия/роль и документы истории/поиска повторно проверяются перед моделью и выдачей |
| POST | `/api/chats` | real | user, department_head, knowledge_admin, admin | Владелец; документы истории проверяются отдельно |
| POST | `/api/users` | real | admin | Admin; история только своя, документы истории проверяются отдельно |
| POST | `/query` | real | user, department_head, knowledge_admin, admin | Живая сессия/роль и актуальные права документов до/после поиска и генерации |
| PUT | `/api/admin/agents/{agentId}/access` | real | admin | Admin; версия принадлежит указанному агенту; изменения с аудитом, удаление только без диалогов |
| PUT | `/api/admin/agents/{agentId}/departments` | real | admin | Admin; валидация объектов и атомарный аудит |
| PUT | `/api/admin/agents/{agentId}` | real | admin | Admin; версия принадлежит указанному агенту; изменения с аудитом, удаление только без диалогов |
| PUT | `/api/admin/audit-events/{eventId}/access` | real | admin | Текущий ACL события до пагинации; авторство/admin не дают чтение; изменение назначений только admin |
| PUT | `/api/admin/documents/{documentId}/access` | real | admin | Изменение ACL только admin; валидация объектов и аудит |
| PUT | `/api/admin/documents/{documentId}/departments` | real | admin | Admin; валидация объектов и атомарный аудит |
| PUT | `/api/admin/documents/{documentId}/enabled` | real | knowledge_admin, admin | Admin любой документ; knowledge_admin все текущие источники назначены; роль/членство/ACL и связи проверяются под блокировками; атомарный аудит |
| PUT | `/api/admin/documents/{documentId}/sources` | real | admin | Только admin; полная замена связей, проверка FK, блокировка документа, версия доступа и атомарный аудит |
| PUT | `/api/admin/documents/{documentId}/version-family` | real | admin | Только admin; блокировка документа, версия доступа и атомарный аудит |
| PUT | `/api/admin/groups/{groupId}/members` | real | admin | Admin; валидация объектов и атомарный аудит |
| PUT | `/api/admin/groups/{groupId}` | real | admin | Admin; валидация объектов и атомарный аудит |
| PUT | `/api/admin/knowledge-sources/{sourceId}/access` | real | admin | Роль и текущий ACL до пагинации; метаданные не меняют назначения; создание/ACL/удаление только admin; аудит изменений |
| PUT | `/api/admin/knowledge-sources/{sourceId}/departments` | real | admin | Admin; валидация объектов и атомарный аудит |
| PUT | `/api/admin/knowledge-sources/{sourceId}` | real | knowledge_admin, admin | Роль и текущий ACL до пагинации; метаданные не меняют назначения; создание/ACL/удаление только admin; аудит изменений |
| PUT | `/api/admin/settings` | real | admin | Только admin; актуальная роль, singleton настроек, атомарное сохранение и аудит |
| PUT | `/api/admin/users/{userId}/departments` | real | admin | Admin; валидация объектов и атомарный аудит |
| PUT | `/api/admin/users/{userId}/role` | real | admin | Admin; валидация объектов и атомарный аудит |

Обе схемы /openapi/v1.json и /openapi/fixtures.json публичны, доступны по HTTP и не читают содержимое ресурсов. Health и корень сервиса также публичны; csrf/login публичны только в смысле отсутствия сессии. Неизвестные маршруты защищает fallback: без сессии 401, с сессией 404.
