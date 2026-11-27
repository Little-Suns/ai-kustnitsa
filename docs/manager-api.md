# API кабинета менеджера (chat-gateway)

Очередь диалогов, которые агент передал человеку, ответы клиенту в тот же чат и метрики для дашборда.
Живёт в chat-gateway рядом с [API чата](chat-api.md): `http://localhost:5100/api/manager/...`,
спецификация — в общем `GET /openapi/v1.json` (тег `Manager`, только в `Development`). Кабинет (UI) — T-504.

## Как устроено

```
клиент ──► gateway ──► agent ── handoff {ticketId, reason, summary, slots} ──► gateway: обращение H-0001 (open)
                                                                                   │
клиент ◄── SSE: message {role: "manager", author} ◄── POST /api/manager/tickets/H-0001/reply
```

- **Номер обращения** выдаёт агент (`H-0001`, `H-0002`, … — последовательность `agent.ticket_number_seq`):
  номер попадает в текст ответа агента («Передал менеджеру, номер обращения H-0001») раньше, чем gateway видит событие.
- **Очередь** — таблица `gateway.tickets`. Gateway создаёт обращение по событию `handoff` агента
  ([контракт](agent-contract.md)), в той же транзакции, что пишет событие в журнал диалога.
- **Пока обращение активно** (`open`, `in_progress`, `answered`), gateway не вызывает агента: сообщение клиента
  сохраняется в истории (менеджер видит его в карточке), в поток уходит `status` с `code: "waiting_manager"`
  (виджет гасит строку «Думаю…»). Ответ менеджера — обычное событие `message` в том же журнале, поэтому клиент получает
  его через тот же SSE, а после перезагрузки — в `GET /messages`.
- **Вернуть агенту / закрыть** — диалог снова ведёт агент. В историю, которую gateway шлёт агенту, попадают
  сообщения менеджера (`role: "manager"`) и сообщения клиента, написанные менеджеру; агент видит их как
  «[Ответ менеджера] …».
- **Журнал агента** (ходы, вызовы инструментов, источники, токены) gateway берёт у агента по HTTP
  (`GET /api/dialogs/{id}/journal`, `GET /api/stats`), в чужую схему не ходит. Агент недоступен — `journal: null`,
  в метриках поля агента `null`.
- **База знаний из диалогов** — у сервиса Knowledge (`GET /api/kb/...`), gateway только проксирует под сессией
  менеджера ([knowledge-learning.md](knowledge-learning.md)).

### Статусы обращения

| Статус | Когда | Агент отвечает? |
| --- | --- | --- |
| `open` | агент передал диалог, менеджер ещё не брал | нет |
| `in_progress` | менеджер взял (`/take`) или клиент написал после ответа менеджера | нет |
| `answered` | менеджер ответил клиенту (`/reply`) | нет |
| `returned_to_agent` | менеджер вернул диалог агенту (`/return`) | да |
| `closed` | менеджер закрыл обращение (`/close`) | да |

`awaitingManager: true` — есть что прочитать: обращение `open` или клиент написал после последнего ответа менеджера.

### Причины передачи (`reason`)

`no_price` — нет цены / недоступно, `public_procurement` — госзакупка, тендер, 44-ФЗ/223-ФЗ, `special_terms` — особые
условия (отсрочка, скидка, нестандартный договор), `complaint` — жалоба, `human_requested` — клиент просит человека,
`not_found` — нет в каталоге и базе знаний, `other` — прочее.

## Авторизация

Одна учётная запись из конфигурации: `Manager:Login` (по умолчанию `manager`), `Manager:Password`
(пусто — вход выключен, `POST /login` отвечает 503). В compose пароль обязателен и задаётся в `.env`
(`MANAGER_LOGIN`, `MANAGER_PASSWORD`, `MANAGER_SECRET`, см. [internals.md](internals.md#стенд)); в `Development` и в `.env.dev` — `manager` / `manager`.

`POST /api/manager/login` ставит cookie `manager_session` (HttpOnly, SameSite=Strict, Path=/api/manager, `Secure` вне
`Development` или по https; `Manager:SecureCookie=false` — снять для стенда по http) и отвечает `{expiresAt, name}` —
самого токена в теле нет, скрипты страницы его не видят. Остальные запросы идут с этой cookie (заголовок
`Authorization` кабинет не принимает). Токен подписан HMAC ключом из логина, пароля и `Manager:Secret`, живёт
`Manager:SessionHours` (12 ч); смена пароля завершает все сессии. `POST /logout` завершает сессию на сервере: её id
попадает в `gateway.revoked_manager_sessions` до истечения токена, так что и скопированная cookie перестаёт работать;
другие сессии живут. Попыток входа с одного IP — не больше `RateLimits:ManagerLoginsPerIpPerMinute` (10).

Кабинет ходит в gateway с того же адреса (nginx или прокси Vite проксируют `/api`): cookie с SameSite=Strict
между доменами не отправится.

## Эндпоинты

```
POST /api/manager/login {login, password}        → 200 {expiresAt, name} + cookie manager_session
POST /api/manager/logout                         → 204 (отзывает сессию, стирает cookie)
GET  /api/manager/tickets?status=&reason=&sort=  → 200 {items, total, counts}
GET  /api/manager/tickets/{ticketId}             → 200 {ticket, messages, quotes, otherTickets, journal}
POST /api/manager/tickets/{ticketId}/take {name?}         → 200 {ticket, message: null}
POST /api/manager/tickets/{ticketId}/reply {text, name?}  → 200 {ticket, message}
POST /api/manager/tickets/{ticketId}/return {text?, name?} → 200 {ticket, message?}
POST /api/manager/tickets/{ticketId}/close {text?, name?}  → 200 {ticket, message?}
GET  /api/manager/conversations?filter=&sort=   → 200 {items, total, counts} — все диалоги, переданные и нет
GET  /api/manager/conversations/{id}            → 200 {conversation, messages, quotes, tickets, journal}
GET  /api/manager/metrics?date=YYYY-MM-DD | ?from=&to=    → 200 {...}
GET  /api/manager/kb/status | /kb/articles | /kb/reviews   → база знаний из диалогов, см. ниже
```

Ошибки — `application/problem+json`: 400 (пустой/длинный текст, неизвестный статус, неверные даты),
401 (нет сессии / неверный пароль), 404 (нет обращения), 409 (обращение уже `closed` / `returned_to_agent`),
503 (вход не настроен).

### `GET /tickets`

| Параметр | Что |
| --- | --- |
| `status` | через запятую: `open,in_progress`; нет — все |
| `reason` | через запятую: `no_price,complaint` |
| `sort` | `newest` (по умолчанию, по времени создания), `oldest`, `updated` (по последнему изменению) |
| `limit`, `offset` | страница, `limit` 1–200, по умолчанию 50 |

```json
{
  "items": [
    {
      "ticketId": "H-0001",
      "conversationId": "01a21790-95c2-7bfa-88d0-632ceeb8a2f9",
      "status": "open",
      "reason": "no_price",
      "summary": "Нет цены или наличия: MDaemon Standard 500 users. Запрос клиента: MDaemon на 500 пользователей",
      "slots": { "product": "MDaemon", "users": "500" },
      "managerName": null,
      "awaitingManager": true,
      "createdAt": "2026-11-26T12:10:00+00:00",
      "updatedAt": "2026-11-26T12:10:00+00:00",
      "takenAt": null, "answeredAt": null, "closedAt": null,
      "lastClientMessageAt": null, "lastManagerMessageAt": null
    }
  ],
  "total": 1,
  "counts": { "open": 1, "in_progress": 0, "answered": 0, "closed": 0, "returned_to_agent": 0 }
}
```

`counts` — по всем обращениям, без учёта фильтров (для вкладок кабинета).

### `GET /conversations` — все диалоги

Очередь показывает не только обращения: диалог, который агент ведёт сам, тоже виден в кабинете вместе с журналом агента
(что спросил клиент, какие инструменты вызваны, источники, токены) и отправленными КП. Отдельного журнала запросов нет —
журнал открывается в карточке диалога.

- В списке — диалоги, где есть хотя бы одно сообщение: `{conversationId, createdAt, endedAt, endReason, lastMessageAt,
  messageCount, firstUserText, lastText, lastRole, quoteCount, ticket}`; `ticket` — последнее обращение диалога или `null`.
  `endedAt`, `endReason` (`idle`) — диалог завершён после `Conversations:IdleEndHours` часов тишины
  ([chat-api.md](chat-api.md#завершение-диалога)); `null` — идёт. В кабинете — состояние «Завершён».
- `filter`: `agent` — не завершён и нет активного обращения (ведёт ассистент; обращение закрыто или возвращено —
  диалог снова у ассистента), `tickets` — передавался менеджеру, `quotes` — клиенту отправлено КП (PDF-вложение или
  ссылка `/api/quotes/`), `ended` — завершён, `all` (по умолчанию). `counts` — по всем пяти, без учёта фильтра.
- `sort`: `updated` (по последнему сообщению, по умолчанию), `newest`, `oldest`; `limit` до 200, `offset`.

`GET /conversations/{id}` — карточка: `conversation` (как в списке), `messages` и `quotes` — как в карточке обращения,
`tickets` — все обращения диалога (новые первыми), `journal` — журнал агента. Диалог без сообщений — 404.
Ответить клиенту можно только в активном обращении (`/tickets/{ticketId}/reply`).

### `GET /tickets/{ticketId}` — карточка

- `ticket` — как в списке;
- `messages` — весь диалог по порядку ходов (ответ агента сразу после вопроса, на который он отвечает, — как в
  `GET /messages`, см. [chat-api.md](chat-api.md)): `{id, turnId, role, text, buttons, attachments, createdAt, author?, form?}`,
  `role` — `user`, `assistant` или `manager`;
- `quotes` — вложения-КП из сообщений агента (`{name, url, contentType}`; `url` вида `/api/quotes/{id}.pdf` — от адреса gateway);
- `otherTickets` — другие обращения этого диалога;
- `journal` — журнал агента как есть (`null`, если агент недоступен):

```json
{
  "conversationId": "…",
  "state": { "slots": { "users": "500" }, "handoffs": ["H-0001"], "...": "…" },
  "turns": [
    {
      "turnId": "…", "userText": "MDaemon на 500 пользователей", "outcome": "handoff",
      "steps": 1, "modelCalls": 2, "inputTokens": 3100, "outputTokens": 60, "totalTokens": 3160, "cost": 0.0012,
      "model": "…", "priceCheck": "ok", "sources": ["https://store.softline.ru/mdaemon/mdaemon-standard/"],
      "error": null, "durationMs": 2400, "createdAt": "…",
      "toolCalls": [
        { "step": 1, "tool": "pick_offer", "input": { "group_id": "16940", "slots": { "users": "500" } },
          "output": "{\"status\":\"unavailable\",…}", "status": "ok", "durationMs": 35, "createdAt": "…" }
      ]
    }
  ],
  "totalTokens": 3160,
  "cost": 0.0012
}
```

`sources` — адреса карточек и статей базы знаний, на которые опирался ответ (клиенту не показываются).

### `POST /tickets/{ticketId}/reply`

```json
{ "text": "Цена на 500 пользователей — 380 000 ₽, пришлю счёт.", "name": "Ольга" }
```

Текст 1–4000 символов. `name` — подпись в чате; нет — `Manager:Name` («Менеджер», в compose — `MANAGER_NAME`). Кабинет всегда передаёт имя учётной записи, поля для подписи в нём нет. Клиент получает событие

```
event: message
data: {"id":"…","turnId":"…","role":"manager","text":"Цена на 500 пользователей — 380 000 ₽, пришлю счёт.","buttons":[],"attachments":[],"createdAt":"…","author":{"role":"manager","name":"Ольга"}}
```

и это же сообщение есть в `GET /api/conversations/{id}/messages`. Статус обращения → `answered`.
Отвечать можно только по активному обращению, иначе 409.

### `POST /tickets/{ticketId}/return` и `/close`

Тело необязательно. `text` — последнее сообщение клиенту от менеджера («Возвращаю вас к ассистенту»), уходит так же,
как `/reply`, в одной транзакции со сменой статуса. Дальше на сообщения клиента отвечает агент.

### `GET /metrics` — для дашборда

Период — локальные даты (смещение `Metrics:UtcOffsetHours`, по умолчанию +3, Москва), включительно:
`?date=2026-11-26` или `?from=2026-11-20&to=2026-11-26`; без параметров — сегодня. Не длиннее `Metrics:MaxDays` (92).

```json
{
  "from": "2026-11-26", "to": "2026-11-26", "utcOffsetHours": 3,
  "conversations": 120,
  "handedOff": 18,
  "tickets": 18,
  "ended": 95,
  "closedWithoutHuman": 80,
  "withoutHumanShare": 0.8421,
  "handoffReasons": { "no_price": 11, "public_procurement": 4, "complaint": 3 },
  "ticketsByStatus": { "open": 5, "answered": 9, "returned_to_agent": 4 },
  "quotesCreated": 23,
  "agentTurns": 410,
  "tokens": { "input": 1200000, "output": 45000, "total": 1245000 },
  "cost": 1.84,
  "savedHours": 19.1,
  "formula": { "minutesPerConversation": 10, "minutesPerQuote": 15, "text": "(завершённые диалоги без менеджера × MinutesPerConversation + КП × MinutesPerQuote) / 60" },
  "days": [ { "date": "2026-11-26", "conversations": 120, "tickets": 18 } ]
}
```

| Поле | Как считается |
| --- | --- |
| `conversations` | диалоги, где клиент написал хотя бы раз за период |
| `handedOff`, `tickets` | диалоги с обращением, созданным за период, и число обращений |
| `ended`, `closedWithoutHuman` | диалоги, завершённые за период (`ended_at`, после `Conversations:IdleEndHours` тишины), и из них те, что ни разу не передавались менеджеру — «закрыто без человека». Идущий диалог ещё может уйти менеджеру, поэтому не считается. Webim-диалоги не завершаются и сюда не попадают |
| `withoutHumanShare` | `closedWithoutHuman / ended` (`null`, если за период ни один диалог не завершился) |
| `handoffReasons`, `ticketsByStatus` | обращения периода по причине и текущему статусу |
| `quotesCreated`, `agentTurns`, `tokens`, `cost` | из журнала агента (`agent.turns`, `agent.tool_calls`: успешные `create_quote`); `cost` — в валюте цен `Llm:*PricePerMillionTokens`; агент недоступен — `null` |
| `savedHours` | `(closedWithoutHuman × Metrics:MinutesPerConversation + quotesCreated × Metrics:MinutesPerQuote) / 60`, 10 и 15 минут по умолчанию — оценка времени менеджера на подбор в чате и на КП вручную |
| `days` | по дням периода: диалоги и обращения |

### База знаний: `GET /kb/...`

Статьи, которые сервис Knowledge сам написал по решённым обращениям и диалогам, и очередь ответов, противоречащих
базе ([как устроено](knowledge-learning.md)). Gateway проксирует во внутренний API Knowledge (`/api/kb/...`) как есть;
Knowledge недоступен — 503.

```
GET  /api/manager/kb/status                      → 200 {enabled, disabledReason, counts: {activeArticles, hiddenArticles, pendingReviews, processed, failed}}
GET  /api/manager/kb/articles?status=active|hidden|all   → 200 [{id, url, question, answer, status, sourceKind, sourceRef, conversationId, sources, mergedCount, createdAt, updatedAt, hiddenAt, hiddenBy}]
POST /api/manager/kb/articles/{id}/hide {name?}  → 200 статья (status: hidden) — откат: из поиска сразу | 404 | 409 уже скрыта
POST /api/manager/kb/articles/{id}/restore       → 200 статья (status: active) | 404 | 409
GET  /api/manager/kb/reviews?status=pending|accepted|rejected|all → 200 [{id, question, answer, sourceKind, sourceRef, conflictUrl, conflictTitle, conflictText, reason, status, articleId, …}]
POST /api/manager/kb/reviews/{id}/accept {name?} → 200 (status: accepted, articleId — новая статья; конфликтующая авто-статья скрывается) | 404 | 409
POST /api/manager/kb/reviews/{id}/reject {name?} → 200 (status: rejected) | 404 | 409
```

`sourceKind` — `ticket` (`sourceRef` — номер обращения) или `dialog` (`sourceRef` — id диалога).
`name` — кто откатил / решил (по умолчанию `Manager:Name`).

## curl-сценарий

Стенд: `docker compose up -d --build` (нужна модель, `LLM_*` — см. [internals.md](internals.md#настройка-модели)) и `curl`, `jq`.
Позиция без цены (MDaemon на 500 пользователей) → передача → ответ менеджера в чат → возврат агенту.

```bash
GW=http://localhost:5100

# 1. Клиент: диалог, подписка на события, вопрос по позиции без цены
CONV=$(curl -s -X POST $GW/api/conversations); ID=$(echo "$CONV" | jq -r .id); TOKEN=$(echo "$CONV" | jq -r .token)
curl -sN "$GW/api/conversations/$ID/events?access_token=$TOKEN" > events.txt & SSE=$!
say() { curl -s -X POST "$GW/api/conversations/$ID/messages" -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' -d "{\"text\":\"$1\"}"; echo; }
say 'MDaemon Standard на 500 пользователей, сколько стоит?'
sleep 15; grep -A1 '^event: handoff' events.txt   # data: {"ticketId":"H-0001","reason":"no_price",…}
# (если модель не передала диалог сама, попросите: say 'Позовите менеджера')

# 2. Менеджер: вход (сессия — cookie, curl хранит её в mgr.cookies) и очередь
curl -s -c mgr.cookies -X POST $GW/api/manager/login -H 'Content-Type: application/json' \
  -d '{"login":"manager","password":"manager"}' | jq
curl -s "$GW/api/manager/tickets?status=open" -b mgr.cookies \
  | jq '.counts, (.items[] | {ticketId, reason, summary, slots})'
TICKET=$(curl -s "$GW/api/manager/tickets?status=open" -b mgr.cookies \
  | jq -r --arg id "$ID" '.items[] | select(.conversationId == $id) | .ticketId')

# 3. Пока диалог у менеджера, агент молчит: в поток приходит status waiting_manager
say 'Жду цену'; sleep 1; grep 'waiting_manager' events.txt

# 4. Карточка: история, сводка, слоты, КП, журнал инструментов с источниками
curl -s "$GW/api/manager/tickets/$TICKET" -b mgr.cookies \
  | jq '{ticket: .ticket.status, messages: [.messages[] | {role, text}], quotes,
         tools: [.journal.turns[].toolCalls[] | {tool, status}], sources: [.journal.turns[].sources[]]}'

# 5. Ответ клиенту: приходит в тот же SSE как message с role manager и подписью
curl -s -X POST "$GW/api/manager/tickets/$TICKET/take" -b mgr.cookies \
  -H 'Content-Type: application/json' -d '{"name":"Ольга"}' | jq .ticket.status
curl -s -X POST "$GW/api/manager/tickets/$TICKET/reply" -b mgr.cookies \
  -H 'Content-Type: application/json' -d '{"text":"Цена на 500 пользователей — по запросу у вендора, пришлю КП сегодня.","name":"Ольга"}' \
  | jq '.ticket.status, .message.author'
sleep 1; grep '"role":"manager"' events.txt

# 6. Вернуть агенту: следующий вопрос снова обрабатывает агент
curl -s -X POST "$GW/api/manager/tickets/$TICKET/return" -b mgr.cookies | jq .ticket.status
say 'Спасибо! А какие ещё почтовые серверы есть?'; sleep 15; kill $SSE
grep '^event:' events.txt | sort | uniq -c

# 7. Метрики дня и проверка авторизации: 401 без cookie и после выхода
curl -s "$GW/api/manager/metrics" -b mgr.cookies | jq
curl -s -o /dev/null -w '%{http_code}\n' "$GW/api/manager/tickets"
curl -s -X POST "$GW/api/manager/logout" -b mgr.cookies
curl -s -o /dev/null -w '%{http_code}\n' "$GW/api/manager/tickets" -b mgr.cookies
```
