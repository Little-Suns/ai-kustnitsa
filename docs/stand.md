# Стенд: https://ai-kustnitsa.littlesuns.ru

Один домен, маршрутизация по путям в host-nginx ([deploy/nginx-ai-kustnitsa.conf](../deploy/nginx-ai-kustnitsa.conf)):

| Путь | Сервис |
| --- | --- |
| `/demo.html`, `/widget.js`, `/empty.html` | widget (127.0.0.1:5104) |
| `/api/*`, `/webim/*`, `/health` | chat-gateway (127.0.0.1:5100), SSE без буферизации, таймаут 600 с |
| остальное | кабинет менеджера manager-ui (127.0.0.1:5105) |

Сервер: `153.80.244.205`, Ubuntu 22.04, Docker + compose, host-nginx + certbot (на хосте есть и другие проекты:
80/443 заняты host-nginx, поэтому Caddy/Traefik не ставим). Код — git-клон в `/opt/ai-kustnitsa`, секреты —
`/opt/ai-kustnitsa/.env` (`chmod 600`, в репо не попадает). Ресурсы малы (1 vCPU, 2 ГБ RAM + 3 ГБ swap): образы
собираются по одному.

## Поднять с нуля

```bash
# 1. Код (gh на сервере залогинен; репо приватный)
gh repo clone Little-Suns/ai-kustnitsa /opt/ai-kustnitsa && cd /opt/ai-kustnitsa

# 2. Секреты: .env из .env.example со случайными значениями
umask 077 && sed \
  -e "s|^POSTGRES_PASSWORD=.*|POSTGRES_PASSWORD=$(openssl rand -hex 32)|" \
  -e "s|^MANAGER_PASSWORD=.*|MANAGER_PASSWORD=$(openssl rand -hex 8)|" \
  -e "s|^MANAGER_SECRET=.*|MANAGER_SECRET=$(openssl rand -hex 32)|" \
  -e "s|^WEBIM_WEBHOOK_SECRET=.*|WEBIM_WEBHOOK_SECRET=$(openssl rand -hex 16)|" \
  -e "s|^ADMIN_TOKEN=.*|ADMIN_TOKEN=$(openssl rand -hex 32)|" \
  -e "s|^CHAT_WIDGET_ORIGIN=.*|CHAT_WIDGET_ORIGIN=https://ai-kustnitsa.littlesuns.ru|" \
  -e "s|^MANAGER_UI_ORIGIN=.*|MANAGER_UI_ORIGIN=https://ai-kustnitsa.littlesuns.ru|" \
  -e "s|^WEBIM_PUBLIC_BASE_URL=.*|WEBIM_PUBLIC_BASE_URL=https://ai-kustnitsa.littlesuns.ru|" \
  .env.example > .env
# вписать LLM_API_KEY=... (ключ polza.ai) в .env

# 3. Сборка по одному образу и запуск (импорт фида и индексация базы знаний — сами при пустой БД)
for s in catalog knowledge agent chat-gateway manager-ui; do docker compose build $s; done
docker compose up -d && docker compose ps    # все (healthy)

# 4. nginx + TLS
cp deploy/nginx-ai-kustnitsa.conf /etc/nginx/sites-available/ai-kustnitsa.littlesuns.ru
ln -s /etc/nginx/sites-available/ai-kustnitsa.littlesuns.ru /etc/nginx/sites-enabled/
nginx -t && systemctl reload nginx
certbot --nginx -d ai-kustnitsa.littlesuns.ru --redirect

# 5. Ежедневный бэкап
mkdir -p /root/backups && cp deploy/cron-ai-kustnitsa /etc/cron.d/ai-kustnitsa
```

Проверка: `curl -fsS https://ai-kustnitsa.littlesuns.ru/health`, открыть `/demo.html` и `/` (вход `manager` /
`MANAGER_PASSWORD` из `.env`).

## Обновить (CD)

Push в `main` → GitHub Actions [`.github/workflows/cd.yml`](../.github/workflows/cd.yml): `dotnet test` → образы
`catalog`, `knowledge`, `agent`, `chat-gateway`, `manager-ui` собираются на раннере и публикуются в
`ghcr.io/little-suns/ai-kustnitsa-<сервис>:<sha>` (и `:latest`) → деплой по ssh. Сервер ничего не собирает.

Деплой — [`deploy/server-deploy.sh`](../deploy/server-deploy.sh), установлен как `/usr/local/bin/ai-kustnitsa-deploy`:
`git checkout -B main <sha>` (compose-файл и `widget/` того же коммита), `docker login ghcr.io` токеном прогона
(`GITHUB_TOKEN`, живёт только пока идёт job, на сервере не хранится), `IMAGE_TAG=<sha>` в `.env`, `docker compose pull` +
`up -d --no-build`, ожидание `/health` до 3 мин, удаление старых тегов наших образов (текущий и предыдущий остаются).

- **Ключ CD** (`ai-kustnitsa-cd`, ed25519) в `/root/.ssh/authorized_keys` привязан к скрипту:
  `command="/usr/local/bin/ai-kustnitsa-deploy",restrict` — им нельзя открыть шелл, только «выкатить коммит».
  Приватная часть — только в секрете `DEPLOY_SSH_KEY` репозитория. Секреты: `DEPLOY_SSH_KEY`, `DEPLOY_KNOWN_HOSTS`
  (`ssh-keyscan -t ed25519 <host>`), `DEPLOY_HOST`, `DEPLOY_USER`.
- **Откат:** Actions → CD → Run workflow, `sha` — коммит, который был на стенде (его образы уже в GHCR): без сборки и
  тестов, только деплой. Текущий тег — `grep IMAGE_TAG /opt/ai-kustnitsa/.env`.
- **Скрипт обновился** (`deploy/server-deploy.sh` в репо) — поставить заново руками:
  `install -m 755 /opt/ai-kustnitsa/deploy/server-deploy.sh /usr/local/bin/ai-kustnitsa-deploy`.
- **Новый сервер:** раздел «Поднять с нуля», затем `IMAGE_PREFIX=ghcr.io/little-suns/ai-kustnitsa` в `.env`, скрипт и
  ключ CD как выше, новые `DEPLOY_*` в секретах; первый деплой — Run workflow без `sha`.
- **Без GitHub** (локальная сборка на сервере, как раньше): `IMAGE_TAG=local docker compose build <сервис> && IMAGE_TAG=local docker compose up -d`.

Если менялись миграции каталога или сборка карточек — пересобрать группы (catalog наружу не опубликован, curl в образе
нет):

```bash
docker compose exec catalog bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080; printf "POST /admin/rebuild-groups HTTP/1.0\r\nX-Admin-Token: %s\r\nContent-Length: 0\r\n\r\n" "$Admin__Token" >&3; cat <&3'
```

Сменился `deploy/nginx-ai-kustnitsa.conf` — certbot дописал в установленный файл TLS-блок, поэтому изменения переносить
руками, затем `nginx -t && systemctl reload nginx`.

### Обновление фида

Catalog сам берёт живой фид (`FEED_URL`, по умолчанию `https://store.softline.ru/feeds/Mindbox.yml.gz`) раз в сутки
от последнего импорта (деплой не перезаливает свежий каталог; в логе при старте — «last import … ago, first refresh
in …»); снапшот из `materials/feed` грузится только в пустую базу. Если фид не скачался,
не разобрался или в нём меньше 90 % текущих позиций — каталог остаётся прежним. Проверить:

```bash
docker compose logs catalog | grep -iE "feed (downloaded|import|refresh)"
```

Обновить сейчас (ответ — счётчики импорта или причина отказа; 422 — фид слишком маленький, 502 — не скачался):

```bash
docker compose exec catalog bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080; printf "POST /admin/refresh-feed HTTP/1.0\r\nX-Admin-Token: %s\r\nContent-Length: 0\r\n\r\n" "$Admin__Token" >&3; cat <&3'
```

## Где что

- Логи: `docker compose logs -f --tail=200 chat-gateway` (agent, catalog, knowledge, …); nginx — `/var/log/nginx/`.
- Состояние: `docker compose ps`, `docker stats --no-stream`.
- Бэкапы: `/root/backups/ai-kustnitsa-YYYY-MM-DD.dump` (03:30, хранятся 7 дней). Восстановить:
  `docker compose exec -T postgres pg_restore -U postgres -d softline --clean < /root/backups/ai-kustnitsa-<дата>.dump`.
- После ребута сервера всё поднимается само (`restart: unless-stopped`), сертификат продлевает certbot (systemd timer).
