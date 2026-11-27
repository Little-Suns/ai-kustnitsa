# API чата (chat-gateway)

Публичное API, через которое с агентом разговаривает виджет — наш или любой фронт Softline.
Четыре эндпоинта: создать диалог, отправить сообщение, слушать события (SSE), прочитать историю.
Ответ агента всегда приходит через поток событий, POST только ставит ход в очередь.

Спецификация OpenAPI: `GET /openapi/v1.json` — только в `Development` (Aspire или локальный compose с `.env.dev`:
`http://localhost:5100/openapi/v1.json`); на публичном стенде не публикуется.

## Коротко

```
POST /api/conversations                      → 201 {id, token, createdAt}
POST /api/conversations/{id}/messages {text} → 202 {messageId, eventId}
GET  /api/conversations/{id}/events          → 200 text/event-stream (SSE)
GET  /api/conversations/{id}/messages        → 200 {messages: [...], lastEventId}
GET  /api/quotes/{id}.pdf                    → 200 application/pdf (КП из вложения)
```

## Доступ к диалогу

Пользователь не авторизуется. `POST /api/conversations` выдаёт `token` — случайную строку на 256 бит, которая
даёт доступ к одному диалогу. Виджет хранит `id` и `token` в `localStorage` и передаёт токен во всех запросах:

- заголовком `Authorization: Bearer <token>`;
- или параметром `?access_token=<token>` — для `EventSource`, который не умеет ставить заголовки. Gateway первым делом
  переносит его в заголовок и убирает из адреса, строка запроса с ним в логи не пишется. Прокси перед gateway пусть
  тоже не пишет query string в access-лог (или пользуйтесь заголовком, как виджет).

Ошибки (тело — `application/problem+json`):

| Код | Когда |
| --- | --- |
| 400 | пустой текст, текст длиннее 4000 символов, тело не JSON |
| 401 | нет токена или токен не от этого диалога |
| 404 | диалога с таким `id` нет |
| 409 | `POST …/messages` в завершённый диалог: `"code": "conversation_ended"` (см. «Завершение диалога») |
| 429 | превышен лимит (запросов, сообщений, ждущих ответа сообщений, открытых потоков — см. «Ограничения»); в заголовке `Retry-After` — через сколько секунд повторить |

## Эндпоинты

### `POST /api/conversations`

Тело не нужно. Ответ `201`:

```json
{ "id": "01a21790-95c2-7bfa-88d0-632ceeb8a2f9", "token": "YQ47hqtQu3P0JMxA982A5JxG59yWZn2wGFnYCDMSig8", "createdAt": "2026-11-26T11:14:41.21+00:00" }
```

### `POST /api/conversations/{id}/messages`

```json
{ "text": "Нужен Kaspersky на 25 ПК" }
```

Ответ `202`: `{ "messageId": "…", "eventId": 1 }`. `messageId` — id сообщения пользователя, он же `turnId` хода:
все события ответа на это сообщение несут `turnId` = `messageId`. Сообщение пользователя тоже приходит в поток
событием `message` с `role: "user"` (так его увидят другие вкладки).

Можно отправлять, не дожидаясь ответа: ходы одного диалога выполняются строго по очереди. Но очередь короткая:
если в диалоге уже ждут ответа `Turns:MaxQueuedPerConversation` сообщений (3) сверх текущего, следующее получает `429`
(`Retry-After: 5`) и не сохраняется. `429` с `Retry-After: 30` — gateway перегружен (`Turns:MaxPendingTotal`).

Диалог завершён (см. «Завершение диалога») — ответ `409`, сообщение не сохраняется:

```json
{ "type": "…", "title": "Conversation ended", "status": 409,
  "detail": "The conversation is over. Start a new one and send the message there.",
  "code": "conversation_ended", "endedAt": "2026-11-27T09:00:00+00:00" }
```

Клиент создаёт новый диалог (`POST /api/conversations`) и отправляет текст туда.

### `GET /api/conversations/{id}/events`

Поток [Server-Sent Events](https://html.spec.whatwg.org/multipage/server-sent-events.html). У каждого события есть `id`
(1, 2, 3, … внутри диалога), `event` (тип) и `data` (JSON в одну строку):

```
retry: 2000

id: 14
event: message
data: {"id":"…","turnId":"…","role":"assistant","text":"…","buttons":[…],"attachments":[],"createdAt":"…"}

: ping
```

- Поток не заканчивается сам, раз в 15 секунд приходит комментарий `: ping`, чтобы прокси не рвали соединение.
- Открытых потоков на диалог — не больше `Sse:MaxConnectionsPerConversation` (3), с одного IP —
  `Sse:MaxConnectionsPerIp` (30); сверх — `429`. Закрывайте поток, когда вкладка его не показывает.
- Без `Last-Event-ID` поток начинается с первого события диалога — так проще всего восстановить весь диалог.
- **Переподключение.** Сервер хранит все события, поэтому продолжить можно с любого места: заголовок
  `Last-Event-ID: N` (его сам отправляет `EventSource` при автопереподключении) или `?lastEventId=N`
  (после перезагрузки страницы). Придут события с `id > N` — без дыр и без дублей. Заголовок важнее параметра.
- После перезагрузки страницы удобнее так: `GET …/messages` → отрисовать историю → подписаться на
  `…/events?lastEventId=<lastEventId из истории>`.

### `GET /api/conversations/{id}/messages`

Финальные сообщения пользователя, ассистента и менеджера (без `status` и `text-delta`), не больше 500 последних:

```json
{
  "messages": [
    { "id": "…", "turnId": "…", "role": "user", "text": "Нужен Kaspersky на 25 ПК", "buttons": [], "attachments": [], "createdAt": "…" },
    { "id": "…", "turnId": "…", "role": "assistant", "text": "…", "buttons": [ … ], "attachments": [ … ], "createdAt": "…" },
    { "id": "…", "turnId": "…", "role": "manager", "text": "…", "buttons": [], "attachments": [], "createdAt": "…",
      "author": { "role": "manager", "name": "Ольга" } }
  ],
  "lastEventId": 19,
  "endedAt": null
}
```

`endedAt` — когда диалог завершился (`null` — идёт). Завершённый диалог по-прежнему читается (`GET …/messages`,
`…/events`), но писать в него нельзя.

**Порядок — по ходам, а не по журналу событий.** Ответ ассистента стоит сразу после сообщения пользователя, на
которое он отвечает (`turnId`), даже если пользователь успел написать ещё раз, пока ответ печатался: в SSE тогда
эхо второго сообщения придёт раньше финального `message` первого хода, а в истории будет «вопрос 1 → ответ 1 →
вопрос 2 → ответ 2». Сообщения менеджера и пользователя встают по времени записи. Тот же порядок — в карточке
менеджера и в истории, которую gateway отдаёт агенту.

## Завершение диалога

Диалог веб-чата не длится вечно: если в нём `Conversations:IdleEndHours` часов (24) нет сообщений и нет активного
обращения к менеджеру (`open`, `in_progress`, `answered`), gateway помечает его завершённым (`ended_at`,
`end_reason = idle`). Клиент, вернувшийся через неделю, начинает новый диалог — со свежим контекстом агента и пустыми
слотами (у агента состояние — по `conversationId`), а кабинет менеджера не копит «вечные» диалоги во вкладке
«Ведёт ассистент».

- Фоновая задача проверяет диалоги раз в `Conversations:IdleSweepMinutes` минут (5). Сообщение клиента в диалог,
  который уже подходит под условие, а задача до него ещё не дошла, завершает его сразу — ответ `409` не зависит от того,
  когда задача запускалась в последний раз.
- Диалог, который ждёт менеджера, не завершается, сколько бы ни молчал. Обращение закрыто или возвращено ассистенту —
  дальше тишина считается как обычно.
- Сообщение, пришедшее в момент завершения, не теряется молча: либо оно успевает раньше и диалог не завершается,
  либо получает `409` (событие диалога и завершение сериализуются блокировкой строки диалога).
- **Webim-диалоги не завершаются.** У Webim свой жизненный цикл чата (`new_chat`, `close_chat`, перевод на
  оператора — [webim.md](webim.md)), и чат Webim привязан к одному диалогу gateway; завершение по тишине их не трогает.
- `Conversations:IdleEndHours` ≤ 0 — выключить завершение.

**Виджет** на `409 conversation_ended` (или если в истории после перезагрузки `endedAt` не `null`) создаёт новый
диалог, запоминает его `{id, token}` и незаметно для клиента переотправляет туда текст. Сообщения прошлого диалога
остаются на экране выше разделителя «Новый диалог · 27 ноября». После перезагрузки страницы виджет показывает
предыдущий диалог (только один — непосредственно предыдущий, его `{id, token}` лежат в `localStorage` как `prev`)
над разделителем, ниже — текущий. Кнопка «Новый диалог» работает так же: текущий диалог уходит выше разделителя.

## События

Все события хода несут `turnId`. Каждый ход заканчивается ровно одним финальным событием:
`message` с `role: "assistant"` или `error` (или `status` `waiting_manager`, если диалог у менеджера — см. ниже). До него идут любые `status` и `text-delta`, `handoff` — где угодно в ходе.

| `event` | `data` | Что делать виджету |
| --- | --- | --- |
| `status` | `{turnId, text, code?}` | показать строку состояния: «Ищу в каталоге», «Готовлю КП». `code` — машинный вид (`thinking`, `searching_catalog`, `preparing_quote`, …), список не закрыт. `queued` — все слоты агента заняты (`Turns:MaxConcurrent`), ход ждёт своей очереди |
| `text-delta` | `{turnId, text}` | дописать кусок в «печатающийся» пузырь ответа на `turnId` |
| `message` | `{id, turnId, role, text, buttons, attachments, createdAt, author?, form?}` | финальное сообщение: заменить печатающийся пузырь (`text` — полный текст, не продолжение дельт); `role: "user"` — эхо сообщения пользователя, сверить по `id` с `messageId` из POST; `role: "manager"` — ответ менеджера (не ход агента, `turnId` = `id`), подпись — `author.name` |
| `handoff` | `{turnId, ticketId?, reason?, text?}` | диалог передан менеджеру: показать номер обращения |
| `error` | `{turnId, code, message}` | ход не удался; `message` — текст для пользователя. Коды gateway: `agent_unavailable`, `agent_timeout`, `agent_incomplete`, `turn_interrupted`; остальные приходят от агента |

**Передача менеджеру.** После `handoff` диалог ведёт менеджер ([manager-api.md](manager-api.md)): на следующие
сообщения агент не отвечает — после эха сообщения приходит `status` с `code: "waiting_manager"` (ход закончен, ответа
агента не будет; это вместо `message`/`error`), а ответ менеджера приходит событием `message` с `role: "manager"` и
`author: {role: "manager", name}` — в любой момент, не в ответ на конкретный ход. Когда менеджер вернёт диалог агенту
или закроет обращение, сообщения снова обрабатывает агент.

Кнопки (`buttons`):

```json
[
  { "type": "reply", "label": "Да, сделать КП", "value": "Да, сделайте КП" },
  { "type": "link", "label": "Открыть в каталоге", "url": "https://store.softline.ru/…" }
]
```

- `reply` — по нажатию отправить `value` как сообщение пользователя (`POST …/messages`).
- `link` — открыть `url` в новой вкладке.

Форма (`form`, T-544) — у сообщения ассистента, когда он уточняет параметры позиции (из `pick_offer` → `need`) или
реквизиты для КП; без формы поля нет (в истории — `null`). Сохраняется с сообщением и приходит в истории:

```json
{
  "id": "offer_params",
  "title": "Параметры",
  "submitLabel": "Подобрать",
  "fields": [
    { "id": "license_type", "label": "Тип лицензии", "type": "select", "required": true,
      "options": [ { "value": "Полная версия", "label": "Полная версия" }, { "value": "Продление", "label": "Продление" } ] },
    { "id": "term_months", "label": "Срок", "type": "select", "required": true,
      "options": [ { "value": "24", "label": "24 мес." }, { "value": "36", "label": "36 мес." } ] },
    { "id": "inn", "label": "ИНН", "type": "text", "required": true, "pattern": "^(\\d{10}|\\d{12})$",
      "error": "ИНН — 10 цифр у организации или 12 у ИП и физлица", "placeholder": "10 или 12 цифр", "value": "6678147298" }
  ]
}
```

- `type`: `select` — один из `options` (`label` показать, `value` — для подстановки), `text` — свободный ввод,
  `pattern` — регулярное выражение JS для проверки (значение без пробелов), `error` — текст ошибки по-русски.
- `required` — без значения не отправлять; `value` — уже известное значение (подставить); `placeholder` — подсказка.
- Отправка формы — обычное сообщение пользователя (`POST …/messages`) из заполненных полей по порядку:
  `{label}: {значение}` через `; ` (для `select` — `label` варианта): «Тип лицензии: Полная версия; Срок: 24 мес.».
  Отдельного API у формы нет, ответ текстом обрабатывается так же.
- Форма активна, пока сообщение последнее в диалоге; после любого нового сообщения — только для чтения.
- Ответ с формой обычно без `reply`-кнопок: форма их заменяет.

Вложения (`attachments`): `{ "name": "КП-123.pdf", "url": "https://…", "contentType": "application/pdf", "size": 48213 }`
(`contentType` и `size` необязательны).
`url` может быть относительным — от адреса gateway: КП приходит как `/api/quotes/{id}.pdf` (PDF отдаёт gateway,
без токена диалога: ссылка со случайным id сама по себе ключ доступа).

Новые типы событий и поля могут появиться — клиент должен пропускать то, чего не знает.

У `EventSource` своё событие `error` (обрыв соединения) совпадает по имени с нашим. Отличаются они тем, что у
нашего есть `data`, у обрыва — нет (см. пример ниже).

## Ограничения

| Что | Значение по умолчанию | Настройка |
| --- | --- | --- |
| Все запросы к `/api` с одного IP | 300 в минуту | `RateLimits:RequestsPerIpPerMinute` |
| Новые диалоги с одного IP | 20 в минуту | `RateLimits:ConversationsPerIpPerMinute` |
| Сообщения в один диалог | 12 в минуту | `RateLimits:MessagesPerConversationPerMinute` |
| Сообщения с одного IP во все диалоги | 30 в минуту | `RateLimits:MessagesPerIpPerMinute` |
| Ходы агента одновременно (виджет и Webim вместе) | 8, остальные ждут со `status` `queued` | `Turns:MaxConcurrent` |
| Сообщения диалога, ждущие ответа, сверх текущего | 3, дальше `429` | `Turns:MaxQueuedPerConversation` |
| Принятые и не законченные ходы всего gateway | 200, дальше `429` | `Turns:MaxPendingTotal` |
| Открытые потоки `/events` одного диалога | 3 | `Sse:MaxConnectionsPerConversation` |
| Открытые потоки `/events` с одного IP | 30 | `Sse:MaxConnectionsPerIp` |
| TCP-соединения gateway | 1000 | `Kestrel:Limits:MaxConcurrentConnections` |
| Длина сообщения | 4000 символов | — |
| Ход агента целиком | 180 секунд | `Agent:TurnTimeoutSeconds` |
| Тишина, после которой диалог завершается | 24 часа | `Conversations:IdleEndHours` |
| Как часто ищутся такие диалоги | раз в 5 минут | `Conversations:IdleSweepMinutes` |

За обратным прокси включите `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, иначе лимиты по IP считаются по адресу прокси.

**CORS.** Сайты, на которых можно встроить виджет, — список `Cors:AllowedOrigins` (в compose — переменные
`Cors__AllowedOrigins__0`, `Cors__AllowedOrigins__1`, …). По умолчанию `https://store.softline.ru`,
в `Development` — `*` (любой). Разрешены `GET`, `POST` и заголовки `Authorization`, `Content-Type`, `Last-Event-ID`.

## Пример на JS

```js
const api = 'https://chat.example.ru';
let { id, token } = JSON.parse(localStorage.getItem('chat') ?? 'null')
  ?? await fetch(`${api}/api/conversations`, { method: 'POST' }).then(r => r.json());
localStorage.setItem('chat', JSON.stringify({ id, token }));

const { messages, lastEventId } = await fetch(`${api}/api/conversations/${id}/messages`,
  { headers: { Authorization: `Bearer ${token}` } }).then(r => r.json());
render(messages);

const events = new EventSource(`${api}/api/conversations/${id}/events?access_token=${token}&lastEventId=${lastEventId}`);
events.addEventListener('status', e => showStatus(JSON.parse(e.data)));
events.addEventListener('text-delta', e => appendDelta(JSON.parse(e.data)));
events.addEventListener('message', e => upsertMessage(JSON.parse(e.data)));
events.addEventListener('handoff', e => showHandoff(JSON.parse(e.data)));
events.addEventListener('error', e => e.data && showError(JSON.parse(e.data))); // без data — это обрыв, EventSource переподключится сам

async function send(text) {
  await fetch(`${api}/api/conversations/${id}/messages`, {
    method: 'POST',
    headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
    body: JSON.stringify({ text }),
  });
}
```

## curl-сценарий

Нужна настроенная модель (`Llm__*`, см. [internals.md](internals.md#настройка-модели)), иначе агент отвечает `error` `agent_error`.
Нужны `curl` и `jq`; стенд — `docker compose up -d --build` или `dotnet run --project src/AppHost`.

```bash
GW=http://localhost:5100

# 1. Диалог и токен
CONV=$(curl -s -X POST $GW/api/conversations); echo "$CONV"
ID=$(echo "$CONV" | jq -r .id); TOKEN=$(echo "$CONV" | jq -r .token)

# 2. Подписка на события в фоне (токен в query — как у EventSource)
curl -sN "$GW/api/conversations/$ID/events?access_token=$TOKEN" > events.txt &
SSE=$!

# 3. Сообщение → 202, ответ придёт в поток
curl -s -X POST "$GW/api/conversations/$ID/messages" \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"text":"Нужен Kaspersky на 25 ПК"}'; echo
sleep 3

# 4. Передача менеджеру и ошибка агента
for t in /handoff /error; do
  curl -s -X POST "$GW/api/conversations/$ID/messages" \
    -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' -d "{\"text\":\"$t\"}"; echo
done
sleep 2; kill $SSE

# 5. Что пришло: message(user), status, text-delta…, message(assistant), …, handoff, …, error
grep '^event:' events.txt | sort | uniq -c

# 6. История и lastEventId
curl -s "$GW/api/conversations/$ID/messages" -H "Authorization: Bearer $TOKEN" \
  | jq -c '.lastEventId, (.messages[] | {role, text})'

# 7. Переподключение: только события после id=5, первым придёт id: 6
curl -sN --max-time 2 "$GW/api/conversations/$ID/events" \
  -H "Authorization: Bearer $TOKEN" -H 'Last-Event-ID: 5' | grep -m3 '^id:'

# 8. Без токена — 401
curl -s -o /dev/null -w '%{http_code}\n' "$GW/api/conversations/$ID/messages"
```
