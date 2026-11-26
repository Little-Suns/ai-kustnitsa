# Контракт chat-gateway → agent

Gateway на каждое сообщение пользователя вызывает agent по HTTP и получает ход диалога потоком событий.
Gateway сохраняет события в журнал диалога и раздаёт клиентам через SSE (см. [chat-api.md](chat-api.md)).
Реализация — `src/Agent/Turns/TurnEndpoint.cs` и `src/Agent/Dialog` (T-501), устройство агента — ниже, в «Агент».

## Запрос

```
POST /api/turns
Content-Type: application/json
Accept: application/x-ndjson
```

```json
{
  "conversationId": "01a21790-95c2-7bfa-88d0-632ceeb8a2f9",
  "turnId": "01a21790-9a77-7925-9762-7c237a1e3a2f",
  "text": "Нужен Kaspersky на 25 ПК",
  "history": [
    { "role": "user", "text": "Здравствуйте" },
    { "role": "assistant", "text": "Здравствуйте! Что подобрать?" }
  ]
}
```

| Поле | Что это |
| --- | --- |
| `conversationId` | id диалога в gateway — ключ для состояния агента (слоты, журнал в схеме `agent`) |
| `turnId` | id хода, он же id сообщения пользователя. Уникален; повтор того же `turnId` — тот же ход (gateway сам не повторяет, но агенту лучше быть к этому готовым) |
| `text` | сообщение пользователя, обрезано по краям, 1–4000 символов |
| `history` | предыдущие финальные сообщения диалога по порядку, без текущего, не больше `Agent:HistoryLimit` (30). `role`: `user`, `assistant` или `manager` (ответы менеджера после передачи, [manager-api.md](manager-api.md)) |

Агент может вести своё состояние по `conversationId` и не смотреть в `history`, а может обходиться только ею.

## Ответ

`200 OK`, `Content-Type: application/x-ndjson`: по одному JSON-объекту в строке, каждая строка сразу отправляется
(flush). Ход заканчивается закрытием потока.

```
{"type":"status","code":"searching_catalog","text":"Ищу в каталоге"}
{"type":"text-delta","text":"Нашёл "}
{"type":"text-delta","text":"два варианта"}
{"type":"message","text":"Нашёл два варианта…","buttons":[{"type":"reply","label":"Сделать КП","value":"Сделайте КП на первый вариант"}],"attachments":[]}
```

Не 2xx — ход не удался, gateway отдаст клиенту `error` с кодом `agent_unavailable`.

### События

| `type` | Поля | Смысл |
| --- | --- | --- |
| `status` | `text`, `code?` | что агент делает сейчас: «Думаю…», «Ищу в каталоге», «Готовлю КП». `text` видит пользователь |
| `text-delta` | `text` | кусок ответа для «печатающегося» вывода; пустые пропускаются |
| `message` | `text`, `buttons?`, `attachments?` | **финальный** ответ. `text` — полный текст (не продолжение дельт), он попадает в историю |
| `handoff` | `ticketId?`, `reason?`, `text?`, `summary?`, `slots?` | диалог передан менеджеру: gateway открывает обращение `ticketId` (H-0001) в очереди менеджера. `reason`: `no_price`, `public_procurement`, `special_terms`, `complaint`, `human_requested`, `not_found`, `other`; `summary` — сводка для менеджера, `slots` — объект слотов диалога. Клиенту уходят только `ticketId`, `reason`, `text` |
| `error` | `code`, `message?` | ход не удался; `message` — текст для пользователя (иначе gateway подставит свой) |

`buttons`: `{ "type": "reply", "label", "value" }` — по нажатию клиент отправит `value` как сообщение;
`{ "type": "link", "label", "url" }` — ссылка. `attachments`: `{ "name", "url", "contentType?", "size?" }`,
`url` должен открываться у клиента в браузере (публичный адрес, не `http://catalog`).

### Правила

1. В ходе ровно одно финальное событие: `message` или `error`. Второе финальное gateway проигнорирует.
2. До финального — любые `status` и `text-delta`; `handoff` — в любом месте, обычно перед `message`
   с текстом «передал менеджеру, номер …».
3. Поток закрылся без финального события → gateway отдаст клиенту `error` `agent_incomplete`.
   Обрыв соединения или битая строка → `error` `agent_unavailable`.
4. Ход целиком не дольше `Agent:TurnTimeoutSeconds` (180 с), иначе gateway закроет запрос и отдаст `error` `agent_timeout`.
5. Неизвестные `type` gateway пропускает — можно добавлять свои события, не ломая gateway.
6. Gateway не повторяет запрос (ход неидемпотентен) и не ставит таймаут на соединение — только общий таймаут хода.
7. Ходы одного диалога приходят строго по одному: следующий — только после закрытия потока предыдущего.
   Ходы разных диалогов идут параллельно.
8. После `handoff` gateway не вызывает агента, пока менеджер не вернёт диалог (или не закроет обращение). Следующий ход
   придёт с `history`, где есть сообщения `manager` и сообщения клиента, написанные менеджеру.

## Агент

`POST /api/turns` в `src/Agent`: цикл «модель + инструменты» на Microsoft.Extensions.AI.

- **Инструменты** — объявления без реализации (`AIFunctionDeclaration`): вызовы модель возвращает агенту, он исполняет
  их сам (`ToolExecutor`): `search_products`, `get_product`, `pick_offer`, `create_quote` → Catalog, `search_kb` → Knowledge
  (HTTP через service discovery, ответ отдаётся модели как есть), `update_slots` и `handoff` — локально. `handoff
  {reason, summary, slots?}`: номер из последовательности `agent.ticket_number_seq` (`H-0001`), неизвестные и старые
  причины сводятся к списку выше (`gov_procurement` → `public_procurement`, `user_request` → `human_requested`, …). Нет эндпоинта /
  сервис лежит → модели уходит `{"status":"unavailable","error":"…недоступен…"}`, ход не падает.
- **История** — свои `agent.messages`; если в `history` от gateway есть сообщения `manager` (диалог был у менеджера),
  берётся она: ответы менеджера идут модели как ассистентские с пометкой «[Ответ менеджера]».
- **Состояние** — `agent.dialogs.state` (jsonb): слоты (`update_slots`), подобранные позиции из `pick_offer` (match),
  показанные карточки, последний подбор (`current_pick` с `need`), номера КП и обращений, все числа из ответов инструментов
  и сообщений клиента. Подставляется в системный промпт каждого хода. История для модели — `agent.messages`
  (если пусто — `history` из запроса).
- **Жёсткие правила в коде:** (1) суммы рядом с ₽/руб в ответе должны быть среди чисел инструментов/клиента этого
  диалога, иначе одна перегенерация без них, потом вырезание (`(цену уточнит менеджер)`); ответ проверяется до отправки,
  поэтому `text-delta` идут после проверки; (2) `pick_offer` → `unavailable` / цена 0 → фраза «Цену и сроки по этой
  позиции уточнит менеджер.» и `handoff` `no_price` (если в ходе не было другого match); (3) `create_quote` — только
  `offer_id` из match этого диалога и с `customer_name`, иначе отказ модели без вызова Catalog.
- **Лимиты** (`Agent:*`): `MaxToolSteps` 8 раундов с инструментами, `TurnTimeoutSeconds` 150 (→ `error` `agent_timeout`),
  `MaxTurnTokens` 80 000 (дальше модель отвечает без инструментов).
- **События:** `status` на каждый инструмент (`searching_catalog` «Ищу в каталоге…», `picking_offer` «Подбираю вариант…»,
  `searching_kb`, `preparing_quote` «Готовлю КП…», `handoff`), `text-delta`, `message` с кнопками (варианты из `need`
  → `reply`; после match — «Сделать КП» и ссылка на товар) и вложением КП (`url` = `Agent:PublicBaseUrl` +
  `/api/quotes/{id}.pdf`; пусто — относительный, его проксирует gateway), `handoff`, `error` (`agent_error`, `agent_timeout`).
- **Журнал:** `agent.turns` (итог хода: токены, стоимость, шаги, результат проверки цен, источники — url карточек и
  фрагментов, клиенту не показываются, финальное событие), `agent.tool_calls` (вход, выход, мс, статус, токены и
  стоимость раунда модели — на первом вызове раунда), `agent.handoffs` (передачи, как их видел агент; сама очередь —
  в gateway). Для кабинета менеджера журнал отдаётся по HTTP: `GET /api/dialogs/{conversationId}/journal` (ходы с
  вызовами инструментов, источниками, токенами и состоянием диалога) и `GET /api/stats?from=&to=` (ходы, диалоги,
  токены, стоимость, успешные `create_quote`, передачи по причинам за период) — см. [manager-api.md](manager-api.md).
- Повтор `turnId` — тот же финальный `message`/`error` из журнала, без повторного вызова модели.

```bash
curl -sN localhost:5103/api/turns -H 'Content-Type: application/json' \
  -d '{"conversationId":"00000000-0000-0000-0000-000000000001","turnId":"00000000-0000-0000-0000-000000000002","text":"Нужен MDaemon Standard","history":[]}'
```
