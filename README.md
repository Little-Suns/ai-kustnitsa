# ИИ-кузница: агент поддержки продаж Softline

ИИ-агент в чате store.softline.ru: подбор продукта, ответы на вопросы, черновик КП, передача менеджеру.
Постановка и архитектура — в [TZ.md](TZ.md), материалы организаторов — в [materials/](materials/README.md).

## Требования

- .NET SDK 10.0.301+ (см. `global.json`)
- Docker (Postgres поднимается в контейнере и в Aspire, и в docker compose)

## Запуск через Aspire (разработка)

```bash
dotnet run --project src/AppHost
```

Поднимает Postgres (`pgvector/pgvector:pg17`, том `ai-kustnitsa-pgdata`) и четыре сервиса, открывает дашборд Aspire
(ссылка с токеном — в консоли, по умолчанию http://localhost:15023). По умолчанию профиль `http`, dev-сертификат не нужен:
если Aspire попросит доверить сертификат — можно отменить.

| Сервис | URL | Health |
| --- | --- | --- |
| chat-gateway | http://localhost:5100 | `/health` |
| catalog | http://localhost:5101 | `/health` |
| knowledge | http://localhost:5102 | `/health` |
| agent | http://localhost:5103 | `/health` |

Проверка service discovery: `curl localhost:5103/api/deps` (agent → catalog, knowledge), `curl localhost:5100/api/deps` (gateway → agent).

## Запуск через docker compose (стенд)

```bash
docker compose up -d --build
curl localhost:5100/health
docker compose down        # -v — удалить и данные Postgres
```

Те же порты, что и в Aspire, Postgres — на `localhost:5432` (`postgres` / `${POSTGRES_PASSWORD:-postgres}`, база `softline`).
Один `Dockerfile` на все сервисы, сервис выбирается `--build-arg SERVICE=<Project>`.

## Тесты

```bash
dotnet build
dotnet test
```

Тесты не требуют Docker: сервис поднимается через `WebApplicationFactory` с `Database:MigrateOnStartup=false`.

## Раскладка

```
src/
  AppHost/          Aspire: Postgres + сервисы, связи
  ServiceDefaults/  OpenTelemetry, health checks (/health, /alive), service discovery, resilience HttpClient,
                    подключение к БД (AddServiceDb) и миграции при старте (MigrateDbAsync)
  ChatGateway/      API чата (REST + SSE)
  Agent/            диалог, слоты, инструменты, журнал        — схема agent
  Catalog/          фид, группы, поиск, pick_offer, КП          — схема catalog
  Knowledge/        обход базы знаний, поиск                    — схема knowledge
tests/<Service>.Tests/  xUnit
```

## База данных

- Одна PostgreSQL с pgvector, база `softline`, **схема на сервис** (`catalog`, `knowledge`, `agent`; gateway без БД).
- Строка подключения у всех одна: `ConnectionStrings:db` (Aspire передаёт через `WithReference`, compose — через `ConnectionStrings__db`).
- EF Core + Npgsql + `Pgvector.EntityFrameworkCore`. У каждого сервиса свой `DbContext` со своей схемой
  и своей таблицей `__EFMigrationsHistory` в ней. Миграции применяются при старте сервиса (с ретраями).
- `CREATE EXTENSION IF NOT EXISTS vector` — в начальных миграциях Catalog и Knowledge.

Новая миграция:

```bash
dotnet ef migrations add <Name> --project src/Catalog -o Data/Migrations
```

## Связи между сервисами

HTTP через service discovery: `HttpClient` с `BaseAddress = https+http://catalog` и т.п.
В Aspire адреса приходят из `WithReference`, в compose — из переменных `services__<name>__http__0`.

## Версии

.NET 10, Aspire 13.6.5, EF Core 10.0.15, Npgsql EF 10.0.4, Pgvector.EntityFrameworkCore 0.3.0. Версии пакетов — в `Directory.Packages.props`.
