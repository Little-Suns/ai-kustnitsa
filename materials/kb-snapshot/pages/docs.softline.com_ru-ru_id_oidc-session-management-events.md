# Обработка событий сессии и сценарии авторизации

## Обзор возможностей

Статья описывает, как приложение реагирует на события сессии и какие сценарии авторизации нужно обработать при интеграции с OpenID Connect Session Management.

Настройка модуля описана [здесь](https://docs.softline.com/ru-ru/id/oidc-session-management-get-started).

## Как приложение узнаёт об изменениях сессии

RP iframe проверяет полученный при авторизации **session\_state** и на основании этого отправляет события в ваше приложение через `postMessage`.

Приложение должно слушать эти события и реагировать.

##

```php
window.addEventListener('message', (event) => {
  // Проверяем, что сообщение пришло с доверенного origin
  if (event.origin !== 'https://your-project.softline.ru') {
    return;
  }

  if (event.data.type === 'oidc_session_changed') {
    console.log('Сессия изменилась');
    window.location.href = '/login?prompt=none';
  }
});
```

Что здесь происходит:

1. Слушаем все postMessage.
2. Отбрасываем сообщения с чужих origin — это защита от подделки.
3. Если пришло событие **oidc\_session\_changed** — перенаправляем пользователя на повторную авторизацию.
   Событие **oidc\_session\_changed** отправляется, если пользователь:
   - вышел из системы;
   - вошёл под другим аккаунтом;
   - переавторизовался;
   - изменил состояние сессии у провайдера.

Что делать при изменении сессии (рекомендуемый алгоритм):

1. Выполнить повторную авторизацию.
2. Получить новый session\_state.
3. Перезапустить RP iframe.

## Сценарии использования

### Первый вход пользователя

При первом входе **session\_state** отсутствует.

Последовательность действий для получения:

1. Перенаправьте пользователя [на авторизацию](https://docs.softline.com/ru-ru/id/oAuth2-authorize) (для закрытых страниц) либо на тихую проверку (для публичных страниц).
   Пример для тихой проверки (пример авторизации см. в [статье про авторизацию](https://docs.softline.com/ru-ru/id/oAuth2-authorize#request-example)).
   ```php
   return redirect()->away(
     'https://login.softline.ru/oauth2/authorize?' . http_build_query([
       'client_id'     => 'abc123xyz',
       'redirect_uri'  => 'https://your-project.softline.ru/oauth2/callback',
       'response_type' => 'code',
       'scope'         => 'auth.data.personal.get',
       'state'         => 'sdfwgdgd6SF',
       'prompt'        => 'none'
     ])
   );
   ```
2. Провайдер возвращает пользователя на адрес редиректа (redirect\_uri), ответ в том числе содержит актуальный [session_state](https://docs.softline.com/ru-ru/id/oAuth2-authorize#response-session_state).
   В случае, если в ответ получена ошибка, см. описание кейса далее.
3. Приложение проверяет подлинность ответа (state из ответа совпадает с state из запроса), и в случае корректности сохраняет **session\_state.**
4. Приложение создаёт **RP iframe**.
5. Начинается мониторинг сессии.

> Важно! Параметр **session\_state** нужно сохранять при любом ответе провайдера, даже если это ошибка (**access\_denied**). Провайдер всегда передает самую актуальную версию **session\_state**.

### Повторный вход пользователя

Если **session\_state** уже сохранён:

- повторная авторизация не нужна;
- RP iframe запускается сразу;
- мониторинг начинается автоматически.

### Успешная авторизация

1. Провайдер перенаправляет пользователя на redirect\_uri и передает в ответе параметры, в том числе **session\_state**.
   ```curl
   /callback?code=def50200b07...&state=s761MQGea2Yt...&session_state=7fd534dab...
   ```
2. Обмен кода на токен:
   ```curl
   curl -X POST "https://login.softline.ru/oauth2/token" \
     -d "grant_type=authorization_code" \
     -d "code=def50200b07..." \
     -d "redirect_uri=https://your-project.softline.ru/oauth2/callback" \
     -d "client_id=abc123xyz" \
     -d "client_secret=your_client_secret"
   ```

   Ответ:
   ```json
   {
     "access_token": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0N",
     "token_type": "Bearer",
     "expires_in": 7200,
     "refresh_token": "tGzv3my0kx0BYrHjWmF2nkdZv9",
     "scope": "auth.data.personal.get"
   }
   ```
3. Получение данных пользователя:
   ```curl
   curl -X GET "https://login.softline.ru/api/v1/auth/user" \
     -H "Authorization: Bearer ACCESS_TOKEN"
   ```
4. Дальнейшие действия:
   - Создайте или обновите пользователя.
   - Авторизуйте его в приложении.
   - Создайте **RP iframe**.

### Сценарий: access\_denied

Получение **error=access\_denied** в ответе означает, что у провайдера нет активной сессии.

Это штатный ответ любого запроса — интерактивного (пользователь не завершил вход) и тихой проверки (`prompt=none`) — когда авторизации нет. Действия зависят от типа страницы, на которой работает приложение, и от того, был ли запрос тихим.

Пример ответа:

```http
/callback?
  state=Eqk5886Ch...
  &session_state=8d0717a9...
  &error=access_denied  &error_description=The+resource+owner+or+authorization+server+denied+the+request.
  &hint=Unauthenticated&message=The+resource+owner+or+authorization+server+denied+the+request
```

В контексте управления сессией **access\_denied** обычно означает, что пользователь больше не авторизован у провайдера.
Например:

- нажал **Выйти**;
- сессия истекла;
- был разлогинен на стороне провайдера.

При получении **error = access\_denied** необходимо:

1. **Если приложение было авторизовано** (сессия потеряна у провайдера) → разлогиньте пользователя, очистите локальную сессию, удалите RP iframe.
2. Дальнейшая обработка зависит от типа страницы:
   - **Закрытая страница** → покажите страницу логина (или предложите вход) и сохраните текущий адрес, чтобы вернуть пользователя туда после успешного входа.
   - **Публичная страница** → оставьте пользователя в гостевом состоянии без принудительного редиректа:
     - **запрос был интерактивным** (пользователь сам нажал «Войти» и отказался) — верните его на страницу, с которой начался вход, при желании показав, что вход не выполнен;
     - **запрос был тихой проверкой** — верните пользователя на исходную страницу без сообщений. Сохраните **session\_state** и создайте RP iframe: вход в другом приложении отследит **oidc\_session\_changed**.

После получения access\_denied тихую проверку сразу не перезапускайте — провайдер ответит той же ошибкой.

> **session\_state** нужно сохранить даже при **access\_denied** — он понадобится для дальнейшей работы RP iframe.
