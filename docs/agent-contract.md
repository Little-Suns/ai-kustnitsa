# Контракт chat-gateway → agent

Gateway на каждое сообщение пользователя вызывает agent по HTTP и получает ход диалога потоком событий.
Gateway сохраняет события в журнал диалога и раздаёт клиентам через SSE (см. [chat-api.md](chat-api.md)).
Пока в agent заглушка-эхо (`src/Agent/Turns/EchoTurnEndpoint.cs`), настоящий агент делается в T-501 по этому контракту.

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
| `history` | предыдущие финальные сообщения диалога по порядку, без текущего, не больше `Agent:HistoryLimit` (30). `role`: `user` или `assistant` |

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
| `handoff` | `ticketId?`, `reason?`, `text?` | диалог передан менеджеру; `reason` — машинная причина (`no_price`, `gov_procurement`, `complaint`, `user_request`, …) |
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

## Заглушка

`POST /api/turns` в `src/Agent` отвечает по этому контракту:

- `status` «Думаю…», `status` «Ищу в каталоге», ответ «Эхо (N сообщений в истории): <текст>» по словам
  (`text-delta`, пауза `EchoStub:DelayMs`, по умолчанию 80 мс), `message` с кнопками `reply` и `link`;
- текст `/handoff` — `handoff` с номером обращения и `message`;
- текст `/error` — `error` `stub_error`.

```bash
curl -sN localhost:5103/api/turns -H 'Content-Type: application/json' \
  -d '{"conversationId":"00000000-0000-0000-0000-000000000001","turnId":"00000000-0000-0000-0000-000000000002","text":"привет","history":[]}'
```
