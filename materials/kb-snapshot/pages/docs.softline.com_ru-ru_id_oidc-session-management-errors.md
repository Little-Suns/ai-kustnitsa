# Диагностика и устранение неполадок

## Включение отладки

По умолчанию логирование выключено. Чтобы включить его, добавьте параметр `debug=true` в URL RP iframe.

##

```
<iframe
  id="rp-iframe"
  src="/rp-iframe.html?client_id=abc123xyz&session_state=session_7f8a9b0c1d2e&op_frame_url=https://login.softline.ru/openid/check_session_iframe&debug=true"
  style="display:none">
</iframe>
```

## Нет session\_state

**Причина**: первый вход пользователя.

**Решение:**

1. Выполнить авторизацию.
2. Получить session\_state.
3. Создать RP iframe.

## Session changed

**Причина:** OIDC-провайдер сообщил об изменении сессии (получено событие [oidc_session_changed](https://docs.softline.com/ru-ru/id/oidc-session-management-get-started#step-6)).

Решение:

1. Повторная авторизация.
2. Получение нового session\_state.
3. Перезапуск iframe.

## Ошибка проверки сессии

**Причина:** RP iframe не смог проверить состояние сессии (получено событие [oidc_session_error](https://docs.softline.com/ru-ru/id/oidc-session-management-get-started#step-6)).

**Решение:**

1. Выполнить повторную авторизацию.
2. Получить новый session\_state.
3. Перезапустить iframe.

## Безопасность

Обязательные требования:

- **Используйте HTTPS**
  Все запросы к OIDC-провайдеру должны выполняться через HTTPS.
- **Проверяйте origin**
  Всегда валидируйте [event.origin в postMessage](https://docs.softline.com/ru-ru/id/oidc-session-management-events). Обрабатывайте сообщения только от доверенных источников.
- **Проверяйте state**
  Обрабатывайте результат авторизации и сохраняйте **session\_state** только если [state](https://docs.softline.com/ru-ru/id/oAuth2-authorize#response-state) из ответа соответствует [state](https://docs.softline.com/ru-ru/id/oAuth2-authorize#state) из вашего запроса.
- **Запрашивайте минимальные [scope](https://docs.softline.com/ru-ru/id/oAuth2-scopes)**
  Не выдавайте приложению лишние права.
