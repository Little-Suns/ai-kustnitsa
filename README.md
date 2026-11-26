# ИИ-кузница: агент поддержки продаж Softline

ИИ-агент в чате store.softline.ru: подбор продукта, ответы на вопросы, черновик КП, передача менеджеру.
Постановка и архитектура — в [TZ.md](TZ.md), материалы организаторов — в [materials/](materials/README.md).
API чата — [docs/chat-api.md](docs/chat-api.md), контракт gateway → agent — [docs/agent-contract.md](docs/agent-contract.md).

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
| chat-gateway | http://localhost:5100 (OpenAPI: `/openapi/v1.json`) | `/health` |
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

Плюс сервис `widget` (nginx) раздаёт виджет чата и демо-страницу: http://localhost:5104/demo.html, см. [widget/README.md](widget/README.md).
Те же порты, что и в Aspire, Postgres — на `localhost:5432` (`postgres` / `${POSTGRES_PASSWORD:-postgres}`, база `softline`).
Один `Dockerfile` на все сервисы, сервис выбирается `--build-arg SERVICE=<Project>`.

## Тесты

```bash
dotnet build
dotnet test
```

Smoke-тесты не требуют Docker: сервис поднимается через `WebApplicationFactory` с `Database:MigrateOnStartup=false`.
Интеграционные тесты `ChatGateway.Tests` поднимают Postgres через Testcontainers — нужен запущенный Docker.

## Раскладка

```
src/
  AppHost/          Aspire: Postgres + сервисы, связи
  ServiceDefaults/  OpenTelemetry, health checks (/health, /alive), service discovery, resilience HttpClient,
                    подключение к БД (AddServiceDb) и миграции при старте (MigrateDbAsync)
  ChatGateway/      API чата (REST + SSE), диалоги и журнал событий   — схема gateway
  Agent/            диалог, слоты, инструменты, журнал        — схема agent
  Catalog/          фид, группы, поиск, pick_offer, КП          — схема catalog
  Knowledge/        обход базы знаний, поиск                    — схема knowledge
  Llm/              общий клиент LLM и эмбеддингов (AddLlm)
widget/             виджет чата на чистом JS (widget.js) и демо-страница
tests/<Service>.Tests/  xUnit; Llm.Tests — с фейковым OpenAI-совместимым сервером на WireMock
```

## База данных

- Одна PostgreSQL с pgvector, база `softline`, **схема на сервис** (`gateway`, `catalog`, `knowledge`, `agent`).
- Строка подключения у всех одна: `ConnectionStrings:db` (Aspire передаёт через `WithReference`, compose — через `ConnectionStrings__db`).
- EF Core + Npgsql + `Pgvector.EntityFrameworkCore`. У каждого сервиса свой `DbContext` со своей схемой
  и своей таблицей `__EFMigrationsHistory` в ней. Миграции применяются при старте сервиса (с ретраями).
- `CREATE EXTENSION IF NOT EXISTS vector` — в начальных миграциях Catalog и Knowledge.

Новая миграция:

```bash
dotnet ef migrations add <Name> --project src/Catalog -o Data/Migrations
```

## Товарный фид (Catalog)

Catalog грузит YML-фид (`materials/feed/store-softline-feed.xml.gz`) в `catalog.categories` и `catalog.offers`:
потоковый `XmlReader` поверх `GZipStream` → Npgsql binary COPY, полная перезаливка в одной транзакции (~5 с).

- Путь — конфиг `Feed:Path`. AppHost передаёт путь из корня репо, compose монтирует `./materials/feed` в `/feed` (read-only).
- При старте импорт запускается в фоне, если `catalog.offers` пуста (`Feed:ImportOnStartup=false` — отключить).
- Вручную: `curl -XPOST localhost:5101/admin/import-feed` (возвращает счётчики) или
  `dotnet run --project src/Catalog -- import-feed` (миграции + импорт + выход; нужны `ConnectionStrings__db` и `Feed__Path`).
- `offers.params` — все `<param>` как есть: `{"имя": ["значение", ...]}`. Нормализованные колонки
  (`Feed/OfferNormalizer.cs`, «другое или отсутствует» → NULL): `users_max` (параметр «К-во пользователей до» или
  «…, 50 пользователей» из названия), `nodes_max`, `term_months` («12 мес.», «1 год»; «бессрочная» → NULL),
  `license_type[]`, `org_type[]` (параметры повторяются), `in_ru_registry`, `platform`, `product_type` (софт / электроника).
- Контрольные числа: 136 040 offers, 9 311 категорий, 44 601 с `available` и `price > 0`, 4 413 различных `group_id`
  + 8 125 offers без `group_id` (вся электроника) — вместе 4 414.

### Карточки товаров (`catalog.product_groups`)

Карточка = семейство вариантов одного продукта; по карточкам идёт поиск, `pick_offer` выбирает вариант внутри.
Пересобираются в той же транзакции, что и импорт фида (~5 с из ~11 с импорта): `Feed/ProductGroupsRebuilder.cs` →
чистые `Feed/ProductGroupBuilder.cs`, `Feed/GroupNamer.cs`. Только карточки: `dotnet run --project src/Catalog -- rebuild-groups`
или `curl -XPOST localhost:5101/admin/rebuild-groups`.

- `key` — `group_id` текстом; позиция без `group_id` — отдельная карточка с ключом `o:<offerId>`.
  Итого 12 538 = 4 413 групп + 8 125 одиночных позиций. `offer_ids[]` — варианты.
- `name` — общий префикс названий вариантов без хвостов про лицензию/срок/пользователей
  («MDaemon Technologies, Ltd. MDaemon Messaging Server (лицензия … на 1 год), 50 пользователей» → «MDaemon Messaging Server»).
- `vendor`, `category_id`, `category_ids[]` (корень → лист, для фильтра по поддереву), `category_path` («Сеть и интернет / Почтовые клиенты»).
- `description` — сегменты описания (` • `), общие для всех вариантов, без «Минимальная покупка».
- `varying_params` — что различается у вариантов и отсортированные значения: `users_max`, `term_months`, `license_type`,
  `org_type`, `platform`, `nodes_max` + прочие `<param>`, если у них ≤ 30 значений; `null` в списке — у части вариантов
  значения нет. `common_params` — то же для параметров, одинаковых у всех вариантов.
- `available_count`, `available`, `price_min`/`price_max` — только по вариантам с `available && price > 0`;
  нет таких — `available = false`, цены NULL. `url`/`picture` — самого дешёвого доступного варианта, иначе первого.
- `in_ru_registry` (хоть у одного варианта), `org_types[]`, `product_type`.
- `search_text` (≤ 1500 символов: название, вендор, категория, ключевые параметры, описание, прочие параметры) —
  для эмбеддинга и полнотекста; `search_vector` — generated `to_tsvector('russian', search_text)` с GIN-индексом.
  Колонка эмбеддинга появится в T-497.

## Настройка модели

Доступ к LLM и эмбеддингам — библиотека `src/Llm` поверх Microsoft.Extensions.AI и OpenAI SDK, подходит любой
OpenAI-совместимый API. Провайдер меняется только конфигом, секция `Llm`:

| Ключ | По умолчанию | Что это |
| --- | --- | --- |
| `BaseUrl` | — | адрес API, например `https://api.openai.com/v1` |
| `ApiKey` | — | ключ; **никогда не коммитим**, только env / user-secrets |
| `ChatModel` | — | модель чата |
| `EmbeddingModel` | — | модель эмбеддингов |
| `EmbeddingDimensions` | 1536 | размер вектора; уходит в запрос и сверяется с ответом, должен совпадать с колонками pgvector |
| `TimeoutSeconds` | 60 | таймаут одной попытки |
| `MaxRetries` | 3 | ретраи на 408/429/5xx с экспоненциальным backoff и учётом `Retry-After` |
| `MaxParallelEmbeddings` | 4 | сколько запросов эмбеддингов одновременно на процесс |
| `EmbeddingBatchSize` | 64 | сколько текстов в одном запросе эмбеддингов |
| `InputPricePerMillionTokens`, `OutputPricePerMillionTokens` | — | цена за 1M токенов, если задана — считается стоимость |

Aspire: значения — параметры AppHost (`llm-base-url`, `llm-api-key`, `llm-chat-model`, `llm-embedding-model`,
`llm-embedding-dimensions`, ключ — секретный). В сервисы передаются только заданные параметры, незаданные не блокируют
запуск. Значения кладём в user-secrets:

```bash
dotnet user-secrets set "Parameters:llm-base-url" "https://api.openai.com/v1" --project src/AppHost
dotnet user-secrets set "Parameters:llm-api-key" "<ключ>" --project src/AppHost
dotnet user-secrets set "Parameters:llm-chat-model" "<модель>" --project src/AppHost
dotnet user-secrets set "Parameters:llm-embedding-model" "<модель>" --project src/AppHost
```

docker compose: переменные `LLM_BASE_URL`, `LLM_API_KEY`, `LLM_CHAT_MODEL`, `LLM_EMBEDDING_MODEL`,
`LLM_EMBEDDING_DIMENSIONS` в окружении или в `.env` рядом с `docker-compose.yml` (он в `.gitignore`).

Без настроек сервисы стартуют, а ошибка с именем недостающего ключа возникает при первом обращении к модели.

В коде: `builder.AddLlm()` (уже вызван в Agent, Catalog, Knowledge) регистрирует `IChatClient` с вызовом функций
и `IEmbeddingGenerator<string, Embedding<float>>` с батчами. Usage (токены, стоимость) пишется в лог `Llm.Chat` /
`Llm.Embeddings` и в метрики/трейсы OpenTelemetry `gen_ai.*` (источник `AiKustnitsa.Llm`); для журнала диалога —
`LlmUsageCalculator.From(response)`, при вызове инструментов usage суммируется по всем запросам к модели.

## Связи между сервисами

HTTP через service discovery: `HttpClient` с `BaseAddress = https+http://catalog` и т.п.
В Aspire адреса приходят из `WithReference`, в compose — из переменных `services__<name>__http__0`.

## Версии

.NET 10, Aspire 13.6.5, EF Core 10.0.15, Npgsql EF 10.0.4, Pgvector.EntityFrameworkCore 0.3.0. Версии пакетов — в `Directory.Packages.props`.
