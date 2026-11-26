# [POST] Обмен кода на токен доступа

## Описание запроса

**Endpoint**: *https://{instance}/oauth2/token*

**Метод**: POST

**Описание**: обменивает код авторизации на токен доступа и обновленный токен.

### Параметры запроса

grant\_type

required

Должен быть **authorization\_code**.

code

required

Код авторизации, полученный на [предыдущем шаге](https://docs.softline.com/ru-ru/id/oAuth2-authorize#successful-response).

redirect\_uri

required

URI для перенаправления после успешной авторизации. Тот же URI, что и при [запросе авторизации](https://docs.softline.com/ru-ru/id/oAuth2-authorize#redirect_uri).

client\_id

required

Идентификатор клиентского приложения.

client\_secret

required

Секретный ключ клиентского приложения.

## Ответ на запрос

### Положительный ответ

#### Пример ответа

```
{
  "access_token": "eyJhbGciOiJSUzI1NiIsInR5....",
  "refresh_token": "8xLnxhdkouixdokzxxcnzxlk...",
  "expires_in": 3600,
  "token_type": "Bearer"
}
```

#### Параметры ответа

access\_token

Токен доступа для аутентификации при запросах к API.

refresh\_token

Обновленный токен для получения нового access\_token после истечения срока действия.

expires\_in

Время жизни токена доступа в секундах.

token\_type

Тип токена.

### Возможные ошибки

#### [HTTP 400] Срок действия авторизационного code истек

В ответе придет ошибка 400 следующего вида:

```bash
{
    "error": "invalid_request",
    "error_description": "The request is missing a required parameter, includes an invalid parameter value, includes a parameter more than once, or is otherwise malformed.",
    "hint": "Authorization code has expired",
    "message": "The request is missing a required parameter, includes an invalid parameter value, includes a parameter more than once, or is otherwise malformed."
}
```

**Решение:** с помощью [запроса авторизации](https://docs.softline.com/ru-ru/id/oAuth2-authorize) повторно получить новый code и передать в теле запроса обмена кода на токен доступа.

#### [HTTP 400] Пустое значение авторизационного code в теле запроса

В ответе придет ошибка 400 следующего вида:

```bash
{
    "error": "invalid_request",
    "error_description": "The request is missing a required parameter, includes an invalid parameter value, includes a parameter more than once, or is otherwise malformed.",
    "hint": "Check the `code` parameter",
    "message": "The request is missing a required parameter, includes an invalid parameter value, includes a parameter more than once, or is otherwise malformed."
}
```

**Решение:** убедитесь, что в теле запроса заполнено значение параметра code, заполните значением, полученным в [запросе авторизации](https://docs.softline.com/ru-ru/id/oAuth2-authorize).

#### [HTTP 400] Указано неверное значение авторизационного code

В ответе придет ошибка 400 следующего вида:

```bash
{
    "error": "invalid_request",
    "error_description": "The request is missing a required parameter, includes an invalid parameter value, includes a parameter more than once, or is otherwise malformed.",
    "hint": "Cannot decrypt the authorization code",
    "message": "The request is missing a required parameter, includes an invalid parameter value, includes a parameter more than once, or is otherwise malformed."
}
```

**Решение:** убедитесь, что в теле запроса верно заполнено значение параметра code, заполните значением, полученным в [запросе авторизации](https://docs.softline.com/ru-ru/id/oAuth2-authorize).

#### [HTTP 400] Авторизационный code был отозван сервером и больше не действителен

В ответе придет ошибка 400 следующего вида:

```bash
{
    "error": "invalid_request",
    "error_description": "The request is missing a required parameter, includes an invalid parameter value, includes a parameter more than once, or is otherwise malformed.",
    "hint": "Authorization code has been revoked",
    "message": "The request is missing a required parameter, includes an invalid parameter value, includes a parameter more than once, or is otherwise malformed."
}
```

**Решение:** с помощью [запроса авторизации](https://docs.softline.com/ru-ru/id/oAuth2-authorize) повторно получить новый code и передать в теле запроса обмена кода на токен доступа.

#### [HTTP 401] Пустое значение client\_id в теле запроса

В ответе придет ошибка 401 следующего вида:

```bash
{
    "error": "invalid_request",
    "error_description": "The request is missing a required parameter, includes an invalid parameter value, includes a parameter more than once, or is otherwise malformed.",
    "hint": "Check the `client_id` parameter",
    "message": "The request is missing a required parameter, includes an invalid parameter value, includes a parameter more than once, or is otherwise malformed."
}
```

#### [HTTP 400] Неверное значение client\_id или client\_secret в теле запроса

В ответе придет ошибка 400 следующего вида:

```bash
{
    "error": "invalid_client",
    "error_description": "Client authentication failed",
    "message": "Client authentication failed"
}
```

**Решение:** убедитесь, что в теле запроса верно заполнены значения параметров client\_id / client\_secret, полученные у команды разработки Softline ID.
