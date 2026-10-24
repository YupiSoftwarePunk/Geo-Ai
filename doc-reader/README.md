# Руководство по локальной разработке **Geo‑AI Doc Reader**

## Требования
- **Docker Desktop** установлен и запущен.
- **PowerShell 7+** (для скрипта `start.ps1`).
- **.NET 8 SDK** (если хотите запускать бекенд напрямую через `dotnet`).
- Файл **`.env`** в корне репозитория (рядом с `compose.yaml`). Пример:
  ```
  # .env – храните этот файл в секрете
  POSTGRES_PASSWORD=ВашБезопасныйПароль
  # необязательные переопределения
  POSTGRES_DB=docreader
  POSTGRES_USER=docreader
  INITIAL_ADMIN_USERNAME=admin
  INITIAL_ADMIN_PASSWORD=admin123
  ```
  Переменная `POSTGRES_PASSWORD` обязательна для Docker Compose. Compose передаёт backend готовую строку в `ConnectionStrings__ChatDatabase`; при прямом запуске её нужно задать отдельно.

## Запуск полного стека через Docker Compose
1. Откройте терминал в корневой папке проекта (`C:\\Users\\Denis\\Documents\\Geo-AI\\Geo-AI`).
2. Поднимите сервисы **в фоне**:
   ```powershell
   docker compose -f compose.yaml up -d
   ```
   Это соберёт фронтенд (`ds-client`) и бекенд (`doc-reader/Dockerfile`), запустит PostgreSQL, Qdrant, Ollama и пр.
3. Проверьте состояние контейнеров:
   ```powershell
   docker compose ps
   ```
   Все сервисы должны отображаться со статусом `healthy`.
4. Откройте UI в браузере – он будет доступен по:
   - Фронтенд: <http://127.0.0.1:3000>
   - Эндпоинты здоровья бекенда (без авторизации):
     - <http://127.0.0.1:5080/health/live>
     - <http://127.0.0.1:5080/health/ready>
5. Остановить и удалить контейнеры (сохранив volume базы данных):
   ```powershell
   docker compose down
   ```
   Чтобы также удалить сохранённые данные PostgreSQL, добавьте `-v`.

## Запуск бекенда без Docker (для отладки)
1. Подготовьте доступный PostgreSQL. База из текущего Compose не публикует порт на host.
2. Обязательно задайте строку подключения к этой БД:
   ```powershell
   $Env:ConnectionStrings__ChatDatabase = "Host=localhost;Port=5432;Database=docreader;Username=postgres;Password=ВашПароль"
   ```
3. Из корня репозитория выполните:
   ```powershell
   dotnet run --project doc-reader/doc-reader.csproj
   ```
   Приложение выполнит миграции, запустится на **порту 8080**. При запуске вместе со стэком Docker оно будет доступно через проброс порта 5080, а при отдельном запуске — напрямую по <http://localhost:8080>.

## Использование поставляемого `start.cmd`
В репозитории есть удобный бат‑файл, который поднимает Docker‑стек и открывает UI в браузере.
```text
start.cmd
```
При запуске файл:
1. Вызывает `start.ps1` (PowerShell), который:
   - Проверяет, что Docker Desktop запущен.
   - Выполняет `docker compose -f compose.yaml up -d`.
   - Ждёт, пока health‑check бекенда не станет успешным.
   - Открывает <http://127.0.0.1:3000> в браузере по умолчанию.
2. При ошибке выводит сообщение и ставит паузу, чтобы вы могли увидеть причину.
> **Подсказка:** если хотите видеть логи в терминале, запустите скрипт напрямую:
> ```powershell
> ./start.ps1 -OpenBrowser:$false
> ```

## Эндпоинты health‑check (общедоступные, без аутентификации)
- **Liveness** – минимальная проверка, что процесс запущен:
  ```bash
  curl http://localhost:5080/health/live
  ```
- **Readiness** – проверка зависимостей (БД, RAG‑pipeline):
  ```bash
  curl http://localhost:5080/health/ready
  ```
Оба запроса возвращают JSON‑payload с полем `status: "Healthy"`, если всё в порядке.

---
*Это руководство поддерживается в актуальном состоянии в соответствии с текущей структурой проекта. При добавлении новых сервисов или изменении портов не забудьте обновить соответствующие разделы.*
