# ИИ-кузница: агент поддержки продаж Softline

ИИ-агент в чате store.softline.ru: подбор продукта, ответы на вопросы, КП в PDF, передача менеджеру.
Постановка и архитектура — в [TZ.md](TZ.md), материалы организаторов — в [materials/](materials/README.md).
API чата — [docs/chat-api.md](docs/chat-api.md), контракт gateway → agent — [docs/agent-contract.md](docs/agent-contract.md),
кабинет менеджера (очередь обращений, ответы клиенту, метрики) — [docs/manager-api.md](docs/manager-api.md)
(логин `manager`; пароль — `MANAGER_PASSWORD` в `.env` для compose, локально `manager` из `.env.dev` и `Development`).
Подключение к чату Webim как «Умный бот 2.0» и мок Webim для демо — [docs/webim.md](docs/webim.md).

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
| chat-gateway | http://localhost:5100 (OpenAPI: `/openapi/v1.json`, только в `Development`) | `/health` |
| catalog | http://localhost:5101 | `/health` |
| knowledge | http://localhost:5102 | `/health` |
| agent | http://localhost:5103 | `/health` |

Проверка service discovery: `curl localhost:5103/api/deps` (agent → catalog, knowledge), `curl localhost:5100/api/deps` (gateway → agent;
только в `Development`).

## Запуск через docker compose

`docker-compose.yml` — **безопасный вариант для публичного стенда**: наружу публикуются только chat-gateway (5100),
widget (5104) и manager-ui (5105); postgres, catalog, knowledge, agent и мок Webim доступны только внутри сети compose.
Секретов по умолчанию нет: без `.env` команда падает с именем переменной
(`required variable POSTGRES_PASSWORD is missing a value: set POSTGRES_PASSWORD in .env (see .env.example)`).

### Локально (разработка)

```bash
cp .env.dev .env                 # тестовые секреты + COMPOSE_FILE=docker-compose.yml:docker-compose.dev.yml
docker compose up -d --build     # с моком Webim: docker compose --profile webim up -d --build
curl localhost:5100/health
docker compose down              # -v — удалить и данные Postgres
```

Без копирования: `docker compose --env-file .env.dev up -d --build`. `docker-compose.dev.yml` добавляет:

- порты всех сервисов на `127.0.0.1` — те же, что в Aspire: gateway 5100, catalog 5101, knowledge 5102, agent 5103,
  widget 5104 (http://localhost:5104/demo.html, см. [widget/README.md](widget/README.md)), manager-ui 5105,
  мок Webim 5106, Postgres `localhost:5432` (`postgres` / `postgres`, база `softline`);
- `ASPNETCORE_ENVIRONMENT=Development` у сервисов: `/openapi/v1.json` и `/api/deps` открыты, cookie кабинета без `Secure`;
- вход в кабинет `manager` / `manager`, Webim смотрит на мок (`demo-token`, `demo-secret`).

`.env.dev` закоммичен и годится только для локального запуска. Ключ модели (`LLM_*`) допишите в свой `.env`.

### Стенд

Развёрнутый стенд https://ai-kustnitsa.littlesuns.ru — runbook в [docs/stand.md](docs/stand.md).

```bash
cp .env.example .env && chmod 600 .env   # заполнить секреты: openssl rand -hex 32
docker compose up -d --build
docker compose ps                        # все сервисы (healthy)
```

| Переменная | Обязательна | Что это |
| --- | --- | --- |
| `POSTGRES_PASSWORD` | да | пароль Postgres (hex: он входит в строку подключения). Меняется только на новом томе, иначе `ALTER USER` |
| `MANAGER_PASSWORD` | да | пароль кабинета менеджера (логин `MANAGER_LOGIN`, по умолчанию `manager`) |
| `MANAGER_SECRET` | да | ключ подписи сессий кабинета; смена завершает все сессии |
| `WEBIM_WEBHOOK_SECRET` | да | секрет в пути вебхука Webim; адаптер включается только с `WEBIM_BASE_URL` и `WEBIM_TOKEN` |
| `ADMIN_TOKEN` | да | заголовок `X-Admin-Token` служебных `/admin/*` catalog и knowledge (импорт фида, переиндексация) |
| `PUBLISH_HOST` | нет | интерфейс для 5100/5104/5105: `127.0.0.1`, если перед ними TLS-прокси на этом же хосте; по умолчанию `0.0.0.0` |
| `COMPOSE_SUBNET` | нет | подсеть сети compose (`172.29.53.0/24`); только из неё gateway доверяет `X-Forwarded-*` |
| `MANAGER_SECURE_COOKIE` | нет | пусто — cookie кабинета `Secure`; `false` — только для стенда по http не на localhost |
| `CHAT_ALLOWED_ORIGIN`, `CHAT_WIDGET_ORIGIN`, `MANAGER_UI_ORIGIN` | нет | CORS: сайты с виджетом, демо-страница, кабинет |

Что ещё сделано для открытого стенда:

- `X-Forwarded-For`/`-Proto` gateway принимает только от прокси из `ForwardedHeaders:KnownNetworks`/`KnownProxies`
  (в compose — подсеть сети compose: nginx кабинета, TLS-прокси в контейнере или на хосте через docker-proxy).
  **Не задавайте `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`**: он доверяет заголовкам от кого угодно, и клиент обходит
  rate limit подменой IP.
- Тело запроса к gateway — не больше 64 КБ, к внутренним сервисам — 4 МБ, иначе 413 (`Kestrel:Limits:MaxRequestBodySize`
  в байтах; применяется в `AddServiceDefaults`, сам хост этот ключ не читает).
- `/openapi/v1.json` и `/api/deps` в gateway — только в `Development`.
- Cookie кабинета — `Secure` вне `Development` (кабинет по http на localhost браузер всё равно принимает).
- Логи Docker: `json-file`, 5 файлов по 20 МБ на контейнер. Healthcheck: .NET-сервисы — `GET /alive`
  (`HEALTHCHECK` в `Dockerfile`), nginx — `wget`; зависимости стартуют по `service_healthy`.
- Теги образов закреплены: `pgvector/pgvector:0.8.7-pg17`, `nginx:1.27.5-alpine`, `node:22.23.5-alpine`,
  `mcr.microsoft.com/dotnet/sdk:10.0.404` / `aspnet:10.0.15`.

Один `Dockerfile` на все сервисы, сервис выбирается `--build-arg SERVICE=<Project>`.
Служебные эндпоинты `/admin/*` Catalog и Knowledge требуют заголовок `X-Admin-Token` = `Admin:Token`
(в compose — `ADMIN_TOKEN` из `.env`, в `.env.dev` — `dev-admin-token`; без настроенного токена — открыты, как в Aspire
и тестах). В командах ниже `$ADMIN_TOKEN` — это значение.

## Тесты

```bash
dotnet build
dotnet test
```

Smoke-тесты не требуют Docker: сервис поднимается через `WebApplicationFactory` с `Database:MigrateOnStartup=false`.
Интеграционные тесты `ChatGateway.Tests`, `Catalog.Tests/Search` и `Knowledge.Tests/SearchIntegrationTests` (поиск, с фейковым генератором эмбеддингов) поднимают
Postgres (`pgvector/pgvector:pg17`) через Testcontainers — нужен запущенный Docker.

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
- Вручную: `curl -XPOST -H "X-Admin-Token: $ADMIN_TOKEN" localhost:5101/admin/import-feed` (возвращает счётчики) или
  `dotnet run --project src/Catalog -- import-feed` (миграции + импорт + выход; нужны `ConnectionStrings__db` и `Feed__Path`).
- Обновление с живого фида (`Feed/FeedRefresher.cs`): `Feed:Url` (пусто — выключено; в compose по умолчанию
  `https://store.softline.ru/feeds/Mindbox.yml.gz`) скачивается во временный файл и импортируется тем же импортом —
  раз в `Feed:RefreshHours` (24; 0 — только вручную) от последнего импорта: рестарт не перезаливает свежий каталог
  (время импорта — `last_analyze` у `catalog.offers` в `pg_stat_user_tables`, импорт делает ANALYZE после commit;
  неизвестно — через 2 мин после старта). Скачивание — не больше `Feed:MaxDownloadMegabytes` (100 МБ, живой фид ~6 МБ),
  одно обновление за раз. Сбой скачивания, битый gzip/XML или фид меньше 90 % текущих offers (или пустой) — откат
  транзакции, каталог остаётся прежним, в логе warning.
  Эмбеддинги изменившихся карточек досчитывает фоновый `GroupEmbeddingIndexer`. Вручную:
  `curl -XPOST -H "X-Admin-Token: $ADMIN_TOKEN" localhost:5101/admin/refresh-feed` (200 — счётчики, 422 — фид отклонён
  как слишком маленький, 502 — не скачался или не разобрался, 409 — импорт или обновление уже идёт). Обрыв запроса
  импорт не прерывает.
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
или `curl -XPOST -H "X-Admin-Token: $ADMIN_TOKEN" localhost:5101/admin/rebuild-groups`.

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
- `is_russian` + `russian_sources[]` — российский продукт и откуда это известно (порядок — по приоритету):
  `registry` — `in_ru_registry`; `name` — в названии или описании варианта есть упоминание реестра российского ПО
  («реестровый №», «в Едином реестре российских программ», «включено в реестр рос. ПО», «(Реестр)», «РРПО»; голое
  «реестр» не считается: в фиде есть «Росреестр», «ИС Реестр имущества», «фильтрация по реестру запрещенных сайтов»);
  `vendor_list` — вендор есть в курируемом списке [`src/Catalog/Data/russian-vendors.txt`](src/Catalog/Data/russian-vendors.txt)
  (точное совпадение `<vendor>` без учёта регистра, кавычек и ё; путь — `Feed:RussianVendorsPath`, файл читается при
  каждой пересборке карточек, правка применяется через `/admin/rebuild-groups`). `is_russian` — только для поиска
  «российского аналога»; НДС в КП зависит лишь от `in_ru_registry`. На фиде: 20 карточек в реестре → 800 российских
  (vendor_list 789, registry 20, name 9).
- `search_text` (≤ 1500 символов: название, вендор, категория, ключевые параметры, описание, прочие параметры) —
  для эмбеддинга и полнотекста; `search_vector` — generated `to_tsvector('russian', search_text)` с GIN-индексом.
- `name_terms` — слова из названий вариантов, которых нет в `name`/`vendor` (редакции, артикулы, версии: «Standard»,
  «KL4863RAQFS»); короткие числа отброшены. `search_fts` — generated tsvector для поиска (см. ниже).

### Поиск товаров (`POST /tools/search_products`)

Инструмент агента: до 5 карточек, компактный JSON для контекста модели (~2 КБ на 5 результатов, кириллица без `\u`-escape).

```bash
curl -s -XPOST localhost:5101/tools/search_products -H 'content-type: application/json' \
  -d '{"query": "нужен MDaemon Standard", "filters": {"in_ru_registry": false, "only_available": false}, "limit": 5}'
```

```json
{"mode": "fulltext", "results": [{"group_id": "394683", "name": "MDaemon", "vendor": "MDaemon Technologies, Ltd.",
  "short": "Почтовые клиенты. Платформа: Windows", "price_min": 47808, "price_max": 270406, "available": true,
  "in_ru_registry": false, "varying_params": {"users_max": "5–100", "term_months": "24, 36",
  "license_type": "Полная версия, Продление"}, "url": "https://store.softline.ru/alt-n-technologies-ltd/-477682/"}]}
```

- `group_id` — ключ карточки (`group_id` текстом или `o:<offerId>`), вход `get_product` / `pick_offer`. Голое число в
  `key` — только `group_id` (1 245 из 4 413 group_id совпадают с id позиций других групп); позиция — `o:<offerId>`
  (карточка этой позиции, сама позиция выбрана); id позиции вместо ключа → `not_found` с подсказкой правильного ключа.
- `price_min`/`price_max` = `null`, если у карточки нет доступного варианта с ценой > 0: цену агент не называет.
- `varying_params` — сжато (числа диапазоном, строки — первые 4 и «+N»), не больше 5 параметров; нет — поле опущено.
- `mode`: `hybrid` (полнотекст + векторы) или `fulltext` (модель эмбеддингов не настроена, индекс пуст или запрос
  не удалось эмбеддить за `Search:QueryEmbeddingTimeoutSeconds`).
- Фильтры (все необязательные): `vendor` (подстрока, без регистра), `category_id` (категория и все подкатегории),
  `in_ru_registry`, `is_russian` («российский аналог»: реестр, упоминание реестра в названии или вендор из списка;
  в ответе — `is_russian` и `russian_sources`), `org_type` (карточки без типов организаций не ограничены и проходят), `product_type`
  (`софт` / `электроника`, понимает `software`/`hardware`/`железо`), `only_available` — **по умолчанию `false`**:
  агент видит и недоступные карточки (без цены, «уточнит менеджер»), иначе на запрос известного продукта ответил бы
  «нет такого». При равных очках доступная карточка выше (`Search:UnavailablePenalty` = 0.8).

Как ранжируется (`src/Catalog/Search`):

1. **Полнотекст** по `search_fts`: `russian` + `simple` по названию и вендору (вес A), `name_terms` (B), `search_text`
   (C/D). Слова запроса — через OR; каждое ищется русской основой как префиксом («почту» → `почт:*` находит
   «почтовый») или точным токеном (артикулы, версии, латиница). Очки — сумма `idf × ts_rank` по словам, поэтому
   редкое «mdaemon» весит больше частого «standard»; голые числа («50 сотрудников») весят ¼. Стоп-слова отбрасываются.
2. **Векторы**: cosine по HNSW в `catalog.group_embeddings` (с `hnsw.iterative_scan`, чтобы фильтры не съедали выдачу).
3. **Точное упоминание**: название карточки целиком в запросе (или запрос в названии) — 2, значимое слово вендора — 1.
4. **Категория** — только с фильтром `is_russian: true`: карточки, у которых слова запроса есть в листовой категории
   (2 очка за слово) или выше по пути (1), при равенстве — с большим числом вариантов. Полнотекст ставит низко
   карточки, у которых «операционная система» есть только в категории («Российские операционные системы»), а не в
   названии. Слова происхождения («российский», «отечественный», «аналог», «РФ») при этом фильтре из полнотекста
   убираются — все кандидаты и так российские (эмбеддинг получает запрос целиком).
5. Списки (по 50 кандидатов) сливаются **RRF** (k = 60), фильтры применяются к каждому.

Эмбеддинги — отдельная таблица `catalog.group_embeddings(key, text_hash, embedding vector(N))`, а не колонка
`product_groups`: импорт фида перезаливает карточки, а эмбеддинги переживают его, и пересчитываются только карточки с
изменившимся `md5(модель:размерность:search_text)`. Таблицу создаёт сервис, а не EF-миграция: `N` =
`Llm:EmbeddingDimensions` известен только из конфига; при смене размерности таблица пересоздаётся. HNSW — только
при `N ≤ 2000` (ограничение pgvector), иначе точный перебор (12,5 тыс. строк).

Фоновая индексация (`GroupEmbeddingIndexer`) — при старте и раз в `Search:IndexIntervalSeconds` (60 с; поиск
изменившихся карточек — один дешёвый запрос), пропускает время импорта. Вручную: `curl -XPOST -H "X-Admin-Token: $ADMIN_TOKEN" localhost:5101/admin/index-embeddings`.
Без `Llm:BaseUrl` / `Llm:EmbeddingModel` индексация выключена с предупреждением в логе, поиск работает по полнотексту.
После обновления схемы на существующей базе нужен `rebuild-groups` (заполнит `name_terms`, `is_russian`).

| Ключ `Search:` | По умолчанию | Что это |
| --- | --- | --- |
| `CandidateLimit` | 50 | кандидатов от каждого ранжировщика до слияния |
| `RrfK` | 60 | константа RRF |
| `UnavailablePenalty` | 0.8 | множитель очков карточки без доступных вариантов |
| `QueryEmbeddingTimeoutSeconds` | 5 | бюджет на эмбеддинг запроса, дальше — только полнотекст |
| `IndexIntervalSeconds` | 60 | период фоновой индексации |
| `IndexBatchSize` | 256 | карточек за раунд индексации |

На реальном фиде (12 538 карточек, без эмбеддингов): p50 6 мс, p95 17 мс по HTTP на localhost (240 запросов, с фильтрами и без).
Векторный запрос на 12,5 тыс. × 1536 по HNSW — 5–55 мс.

### КП (`create_quote`)

`POST /tools/create_quote {items: [{offer_id, qty}], customer_name, payment: prepay|postpay, idempotency_key?}` →
`{quote_id, number, url, total, vat, vat_note?, valid_until, items[]}`; PDF — `GET /quotes/{id}.pdf` в catalog,
снаружи — через gateway `GET /api/quotes/{id}.pdf` (`url` в ответе относительный, базу подставляет агент/виджет).

- Позиции только из `catalog.offers` с `available && price > 0`, иначе 400 `{status: "invalid", error, items: [{index, offer_id, reason}]}`
  с причиной по каждой позиции. Одна позиция дважды — одна строка с суммой количеств. Позиция-полоса узлов
  («К-во узлов» 10…14, цена за узел) — `qty` = число узлов и должно лежать в полосе, иначе 400 с подсказкой.
- `idempotency_key` (≤ 200 символов, передаёт агент): повтор с тем же ключом — то же КП (уникальный индекс
  `catalog.quotes.idempotency_key`, гонка параллельных повторов тоже отдаёт одно КП).
- Цена из фида итоговая и не пересчитывается: сумма строки = `price × qty`, «в т.ч. НДС» = сумма × 22/122 с округлением
  до копеек по строке, итог = сумма строк. ПО из реестра (`in_ru_registry`) — «без НДС» (подп. 26 п. 2 ст. 149 НК РФ),
  кроме позиций, в названии которых «с НДС», «техподдерж», «поддержк», «услуг» (техподдержка и услуги не освобождены;
  например offer 503172) — список `Quote:VatNotExemptMarkers` через `;`.
- Номер `КП-ГГГГММДД-NNNN` (сквозная последовательность `catalog.quote_numbers`), дата по Москве.
- PDF на QuestPDF (Community license) по структуре `materials/kp-template.pdf`, шрифт PT Sans (OFL) встроен в сборку.
  Без логотипа-картинки, печати и подписи. КП окончательное: уходит клиенту сразу, без проверки менеджером.
- Хранение: `catalog.quotes` — позиции (jsonb), суммы и сам PDF (`bytea`); КП не меняется, даже если цены в фиде поменялись.
- Настройки — секция `Quote` в `src/Catalog/appsettings.json`:

| Ключ | По умолчанию |
| --- | --- |
| `VatRate` | 22 |
| `RuRegistryVatExempt` | true |
| `VatNotExemptMarkers` | `с ндс;техподдерж;поддержк;услуг` |
| `ValidDays` | 10 |
| `DeliveryTerm` | «1–3 рабочих дня, электронная поставка» |
| `NumberPrefix`, `TimeZone` | `КП`, `Europe/Moscow` |
| `CompanyName`, `LegalName`, `Address` (строки через `\n`), `Contacts`, `Sites` | реквизиты из шаблона |
| `SignerName`, `SignerTitle` | подписант из шаблона |

## База знаний (Knowledge)

Источники — https://docs.softline.com/ru-ru (весь раздел) и https://store.softline.ru/delivery_info/. Обход один раз
сохраняется снимком в репо (`materials/kb-snapshot/`: `index.json` с url, заголовком и датой + по markdown-файлу
на страницу в `pages/`), стенд индексирует снимок и от доступности сайтов не зависит.

- Обход: `dotnet run --project src/Knowledge -- crawl` (БД не нужна). BFS в пределах раздела, robots.txt,
  пауза ≥ 1 с между запросами, User-Agent `AiKustnitsa/0.1 (hackathon prototype)` (store.softline.ru отвечает 403 на
  UA со словом «Bot»). Настройки — секция `Crawler`: `MaxPages` (500), `DelayMilliseconds` (1000), `Seeds`
  (`Url`, `Scope`, `MaxDepth`). HTML → markdown: берётся `<article>`/`<main>`, навигация, шапка, подвал, хлебные
  крошки, картинки и оглавления из якорных ссылок вырезаются.
- Индексация: при старте в фоне, если `knowledge.chunks` пуста (или модель настроена, а у части фрагментов нет
  эмбеддингов); вручную — `curl -XPOST -H "X-Admin-Token: $ADMIN_TOKEN" localhost:5102/admin/reindex` или `dotnet run --project src/Knowledge -- index`
  (миграции + индексация + выход; нужен `ConnectionStrings__db`). Путь к снимку — `Knowledge:SnapshotPath`
  (AppHost передаёт путь из репо, compose монтирует `./materials/kb-snapshot` в `/kb-snapshot`), без него ищется
  `materials/kb-snapshot` вверх от текущего каталога. Если у больше 10 % страниц из `index.json` нет файла в `pages/`
  (недомонтированный том), индексация отказывается (409 / ошибка в логе) и фрагменты не трогает
  (`Knowledge:MaxMissingPageShare`).
- Нарезка по заголовкам, 500–800 токенов (оценка ~3 символа на токен), длинные разделы режутся по абзацам с
  перекрытием ~100 токенов, короткие соседние разделы склеиваются. Каждый фрагмент хранит url, заголовок страницы и
  путь заголовков («Раздел > Подраздел»). Страницы короче 200 символов (хабы из ссылок) не индексируются.
- `knowledge.chunks`: `tsv` — сгенерированный tsvector (russian с весами A/B + simple), GIN; `embedding vector(N)`
  с HNSW (cosine) — колонку создаёт индексатор, N = `Llm:EmbeddingDimensions` (при смене размера колонка
  пересоздаётся). Повторная индексация идемпотентна: ключ (url, номер фрагмента) + sha256 текста; неизменённые
  фрагменты не трогаются, эмбеддинги для них не пересчитываются.
- Без настроенной модели (`Llm:BaseUrl` + `Llm:EmbeddingModel`) индексируется только полнотекст, в лог — предупреждение;
  эмбеддинги досчитаются при следующем старте или `reindex`, когда модель появится.

Инструмент агента:

```bash
curl -s localhost:5102/tools/search_kb -H 'Content-Type: application/json' -d '{"query":"сроки доставки","limit":3}'
# {"query":"…","mode":"hybrid|fulltext","results":[{"url":"…","title":"…","heading":"…","text":"…","score":0.03}]}
```

Гибрид: полнотекст и косинусная близость pgvector, по 20 кандидатов, слияние Reciprocal Rank Fusion (k = 60).
`limit` по умолчанию 3, максимум 5 (5 фрагментов ≈ 11 000 символов — чуть меньше `Agent:MaxToolOutputChars`). Без эмбеддингов (`mode: fulltext`) — только полнотекст.
Запрос длиннее 1000 символов — 400 (`Knowledge:SearchMaxQueryChars`). На эмбеддинг запроса — свой бюджет 5 с
(`Knowledge:SearchEmbeddingTimeoutMs`), дальше ответ из полнотекста (`mode: fulltext`), а не ожидание ретраев модели.

Полнотекст: слова запроса через OR (`ts_rank`; если в запросе только стоп-слова — конфигурация simple), разговорные
формы раскрываются («физлицо» → фраза «физическое лицо», «купить» → «приобретать», ИП, юрлицо), ранг умножается на
вес источника `Knowledge:SourceBoosts` (store.softline.ru ×2, docs.softline.com/ru-ru/lk ×1.5, статьи из диалогов
`kb://auto/` ×2.5): большая часть
docs.softline.com — документация для вендоров и мерчантов, а не для покупателей магазина.

Автопополнение из диалогов (T-509, [docs/knowledge-learning.md](docs/knowledge-learning.md)): закрытые менеджером
обращения и диалоги агента, закончившиеся КП или благодарностью клиента, фоновая служба Knowledge обобщает моделью в
статьи «вопрос — ответ» без персональных данных, цен и номеров (проверка регэкспами), сливает дубли, противоречия
отправляет в кабинет «на проверку». Статьи (`knowledge.chunks.source = auto`, url `kb://auto/{id}`) сразу находит
`search_kb`, откат — «Скрыть» в разделе «База знаний» кабинета. Без `Llm:ChatModel` выключено (предупреждение в логе);
прогнать вручную — `curl -XPOST -H "X-Admin-Token: $ADMIN_TOKEN" localhost:5102/admin/learn`.

Снимок от 26.11.2026: 433 страницы (432 из docs.softline.com/ru-ru + delivery_info), 3,6 МБ; 425 страниц
индексируются (короче 200 символов — хабы), 1 115 фрагментов. 11 страниц docs отдают пустой `<article>` без JS
(битые ссылки и часть API-справочника checkout) — они не сохраняются.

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

Выбранный провайдер — [polza.ai](https://polza.ai) (OpenAI-совместимый агрегатор, оплата в рублях):
`BaseUrl=https://api.polza.ai/api/v1`, `ChatModel=minimax/minimax-m3.1-flash`,
`EmbeddingModel=openai/text-embedding-3-small`, `EmbeddingDimensions=1536`. Ключ — у владельца аккаунта, в репо его нет.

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
`LLM_EMBEDDING_DIMENSIONS` в окружении или в `.env` рядом с `docker-compose.yml` (он в `.gitignore`; шаблон — `.env.example`).

Без настроек сервисы стартуют, а ошибка с именем недостающего ключа возникает при первом обращении к модели.

В коде: `builder.AddLlm()` (уже вызван в Agent, Catalog, Knowledge) регистрирует `IChatClient` с вызовом функций
и `IEmbeddingGenerator<string, Embedding<float>>` с батчами. Usage (токены, стоимость) пишется в лог `Llm.Chat` /
`Llm.Embeddings` и в метрики/трейсы OpenTelemetry `gen_ai.*` (источник `AiKustnitsa.Llm`); для журнала диалога —
`LlmUsageCalculator.From(response)`, при вызове инструментов usage суммируется по всем запросам к модели.

## Связи между сервисами

HTTP через service discovery: `HttpClient` с `BaseAddress = https+http://catalog` и т.п.
В Aspire адреса приходят из `WithReference`, в compose — из переменных `services__<name>__http__0`.
Gateway ходит в agent (ходы диалога) и в catalog (PDF КП для `/api/quotes/{id}.pdf`).

## Версии

.NET 10, Aspire 13.6.5, EF Core 10.0.15, Npgsql EF 10.0.4, Pgvector.EntityFrameworkCore 0.3.0, QuestPDF 2026.9.2 (Community license). Версии пакетов — в `Directory.Packages.props`.
