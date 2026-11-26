# Кабинет менеджера (manager-ui)

Рабочее место менеджера: очередь обращений, которые ИИ-консультант передал человеку, карточка обращения с историей
диалога и журналом агента, ответ клиенту в тот же чат, дашборд экономии. React 19 + TypeScript + Vite + Tailwind 3,
дизайн-система — копия `@slidzy/ui` (см. ниже). Ходит в [API кабинета](../docs/manager-api.md) chat-gateway.

| Экран | Адрес | Что там |
| --- | --- | --- |
| Вход | — | логин и пароль из конфига gateway (`Manager:Login` / `Manager:Password`, на стенде `manager` / `manager`) |
| Очередь | `#/queue` | номер, клиент/диалог, сводка, слоты, причина, статус, время; вкладки по статусам, фильтр по причине, сортировка; обновляется каждые 7 с |
| Карточка | `#/ticket/H-0001` | диалог с подписями (клиент / ассистент / менеджер), сводка агента, слоты, КП (PDF), другие обращения диалога, журнал ассистента (ходы, вызовы инструментов со входом и ответом, источники, токены) — свёрнут; ответ клиенту, «Взять в работу», «Вернуть ассистенту», «Закрыть»; обновляется каждые 5 с |
| База знаний | `#/kb` | статьи, которые ассистент сам написал по решённым обращениям и диалогам ([как устроено](../docs/knowledge-learning.md)): вопрос, ответ, ссылка на обращение, сколько раз подтверждено; «Скрыть» (откат, из поиска сразу) / «Вернуть»; вкладка «На проверку» — новый ответ рядом с тем, что сейчас в базе, «Принять новый ответ» / «Отклонить» (число ждущих — в меню); обновляется каждые 15 с |
| Дашборд | `#/dashboard` | диалоги, доля без человека, передано менеджеру, причины передачи, обращения по статусам, КП, токены, расход на модель, сэкономленные часы (формула — в [manager-api.md](../docs/manager-api.md#get-metrics--для-дашборда)); сегодня / 7 / 30 дней |

Светлая и тёмная тема (переключатель в меню; по умолчанию — как в системе), вёрстка без горизонтального скролла от 375 px.
Подпись менеджера в чате (поле «Подпись» под ответом) хранится в браузере; по умолчанию — `name` из ответа `/login`.
Число новых обращений — в меню и в заголовке вкладки.

## Запуск в разработке

Нужен Node.js 22+ и запущенный chat-gateway (`docker compose up -d` или Aspire, см. корневой README).

```bash
cd manager-ui
npm ci
npm run dev                      # http://localhost:5173, /api проксируется на http://localhost:5100
GATEWAY_URL=http://localhost:5200 npm run dev   # другой адрес gateway
```

Прокси Vite держит кабинет и API на одном origin, как nginx в контейнере, — сессионная cookie работает, CORS не нужен.

## Сборка и проверка

```bash
npm run typecheck   # tsc
npm run build       # tsc + vite build → dist/
```

## Docker

`Dockerfile` — multi-stage: `node:22.23.5-alpine` собирает `dist/`, `nginx:1.27.5-alpine` раздаёт статику и проксирует `/api/`
на chat-gateway (`GATEWAY_UPSTREAM`, по умолчанию `http://chat-gateway:8080`; конфиг — `nginx.conf.template`).
В `docker-compose.yml` это сервис `manager-ui` на порту **5105**: http://localhost:5105.

```bash
cp .env.dev .env   # один раз: тестовые секреты для локального compose (см. корневой README)
docker compose up -d --build manager-ui
```

Сессия — HttpOnly cookie `manager_session`, которую ставит `POST /api/manager/login`: токен в JS не хранится.
Поэтому кабинет и gateway должны быть на одном origin — через этот nginx или любой другой обратный прокси.
Если кабинет всё же раздаётся с другого домена без прокси, нужен вход с bearer-токеном и `Cors:AllowedOrigins`
(`MANAGER_UI_ORIGIN` в compose) — сейчас кабинет так не умеет.

Заголовки безопасности nginx ставит на уровне `server` с `always` (и на ошибках): `X-Content-Type-Options`, `Referrer-Policy`,
`X-Frame-Options`, CSP для страниц кабинета (`script-src 'self'`, `style-src 'self'`, без inline — тема до отрисовки
подключается файлом `public/theme-init.js`; на `/api/` CSP нет, чтобы PDF КП открывался встроенным просмотрщиком),
HSTS — только за TLS-прокси (`X-Forwarded-Proto: https`). Кэш задаётся `expires`, а не `add_header` в `location`, — иначе
nginx отбросил бы заголовки уровня `server`.

Устойчивость: опрос применяет только ответ последнего запроса; недописанный ответ клиенту хранится в `sessionStorage`
по номеру обращения — истекла сессия, вход, и текст на месте; после отправки стирается только отправленный текст
(допечатанное во время запроса остаётся). Ссылки из данных сервера (журнал, КП, вложения, база знаний) — только
`http(s)` и относительные (`safeHref`), остальное — текстом.

## Раскладка

```
src/
  ui/             копия @slidzy/ui: токены и tailwind-preset, base.css, шрифты Onest / Fira Code, компоненты, тема
  api/            типы и клиент API кабинета (fetch, cookie-сессия, 401 → экран входа)
  app/            App (проверка сессии), Shell (меню: слева на десктопе, вкладки снизу на телефоне), тема, подпись
  features/       login, queue, ticket (карточка, журнал), dashboard
  lib/            форматирование, опрос по таймеру, hash-маршруты
```

## Дизайн-система: откуда `src/ui`

Скопировано из приватного репозитория [slidzy/app](https://github.com/slidzy/app), пакет `packages/ui` (`@slidzy/ui`),
коммит `19eb305` (25.11.2026) — без git-зависимости, чтобы стенд собирался без доступа к приватному репо:

| Файл | Источник | Изменения |
| --- | --- | --- |
| `tailwind-preset.js` | `packages/ui/tailwind-preset.js` | нет |
| `styles/base.css`, `styles/fonts.css` | `packages/ui/src/styles/` | нет (шрифты — из `@fontsource/onest`, `@fontsource/fira-code`) |
| `components/Button`, `TextField`, `Chip`, `Segmented`, `cx` | `packages/ui/src/components/` | нет |
| `hooks/useMediaQuery.ts` | `packages/ui/src/hooks/` | нет |
| `lib/theme.ts` | `packages/ui/src/lib/theme.ts` | свой ключ `manager-ui.theme`, по умолчанию «как в системе», убраны цвета частиц для canvas |

Раскладка экранов (острова на фоне `shell`, меню слева, `Section`, `Badge`) — по образцу `slidzy/app/admin`
(`admin/src/app/Shell.tsx`, `admin/src/ui/parts.tsx`). Правило то же: только токены пресета (`bg-island`, `text-fg-2`,
`rounded-island` …), без произвольных цветов.
