# [GET] Запрос авторизации

## Описание запроса

**Endpoint**: *https://{instance}/oauth2/authorize*

**Метод**: GET

**Описание**: запускает процесс авторизации для получения кода авторизации.

### Параметры запроса

client\_id

required

Идентификатор клиентского приложения.

redirect\_uri

required

URI для перенаправления после успешной авторизации.

response\_type

required

Тип ожидаемого ответа, должен быть code.

scope

required

Список запрашиваемых прав доступа, разделенных пробелами. См. [справочник](https://docs.softline.com/ru-ru/id/oAuth2-scopes).

state

required

Уникальный идентификатор состояния для предотвращения атак.
Будет возвращен в ответе. Используйте его для проверки достоверности ответа.

code\_challenge

Хэш кода верификации PKCE.

code\_challenge\_method

Метод хэширования кода верификации PKCE, по умолчанию plain.

prompt

Варианты значений:

- none
- login
- consent

Используется при необходимости, узнайте [подробнее о возможных значениях и сценариях их использования](https://docs.softline.com/ru-ru/id/oAuth2-promt).

### Пример запроса

Приложение перенаправляет пользователя на URL авторизации сервера:

```bash
GET https://login.softline.ru/oauth2/authorize?response_type=code&client_id=e7f2a45b-3198-4d0c-b2e9-c9dbbe2595e3&scope=auth.data.personal.get&state=sdfwgdgd6SF&redirect_uri=https://localhost/auth/callback
```

В этом примере передаются следующие параметры:

- **response\_type** - тип ожидаемого ответа, должен быть **code**.
- **client\_id** - идентификатор клиентского приложения, полученный у команды разработки Softline ID.
- **scope** - перечень запрашиваемых прав доступа, в примере указан **auth.data.personal.get**. См. также [перечень всех доступных прав доступов (scopes)](https://docs.softline.com/ru-ru/id/oAuth2-scopes).
- **state** - уникальный идентификатор с вашей стороны, будет возвращен в ответе. Используйте, чтобы подтвердить достоверность ответа.
- **redirect\_uri** - URI для перенаправления после успешной авторизации, в примере указан как https://localhost/auth/callback. Необходимо указывать разрешенный адрес, который вы передали команде разработки Softline ID при создании клиентской oauth-учетной записи (см. [перечень необходимых данных](https://docs.softline.com/ru-ru/id/oAuth2-get-started)).
- **Дополнительно:** Запрос может содержать prompt (см. [описание значений и сценарии использования](https://docs.softline.com/ru-ru/id/oAuth2-promt)).

## Ответ на запрос

### Параметры ответа

code

Код авторизации.
Возвращается только при успешной авторизации, как GET-параметр к redirect\_uri.

state

Уникальный идентификатор состояния для предотвращения атак.
Должен соответсвовать параметру state из вашего запроса. Соответствие подтверждает, что вы получили ответ на отправленный вами запрос.

session\_state

Уникальный идентификатор сессии пользователя.
Возвращается только успешной авторизации или при ошибке access\_denied, как GET-параметр к redirect\_uri. Используйте для [отслеживания изменении сессии пользователя](https://docs.softline.com/ru-ru/id/oidc-session-management-events).

error

Код ошибки.
Параметр передается только в случае ошибки.
Возможные значения:

- **invalid\_client** - неверно указано значение client\_id или redirect\_uri.
- **unsupported\_grant\_type** - client\_id был не заполнен или неверно указан response\_type.
- **access\_denied** - пользователь не был авторизован (например, нажал "выйти", сессия истекла, был разлогинен на стороне провайдера).

error\_description

Описание ошибки.
Параметр передается только в случае ошибки.

message

Описание результата авторизации.
Параметр передается только в случае ошибки.

### Положительный ответ

Если авторизация прошла успешно, пользователь будет перенаправлен на redirect\_uri с кодом авторизации в параметре **code**.

Например, если **redirect\_uri** равен "https://localhost/auth/callback",
то пользователь будет перенаправлен на:

```bash
https://localhost/auth/callback?code=def50200b07...&state=s761MQGea2Yt...&session_state=7fd534dab...
```

### Примеры ошибок

#### Неверно указано значение client\_id

В ответе придет ошибка в теле страницы следующего вида:

```bash
{
     "error":"invalid_client",
     "error_description":"Client authentication failed",
     "message":"Client authentication failed"
}
```

**Решение**: необходимо указать корректный client\_id, полученный у команды разработки Softline ID.

#### [HTTP 400] Пустое значение client\_id

В ответе придет ошибка 400 и соощение в теле страницы следующего вида:

```bash
{
    "error": "unsupported_grant_type",
    "error_description": "The authorization grant type is not supported by the authorization server.",
    "hint": "Check that all required parameters have been provided",
    "message": "The authorization grant type is not supported by the authorization server."
}
```

**Решение:** необходимо указать корректный client\_id, полученный у команды разработки Softline ID.

#### [HTTP 400] Неверно указан/пустое значение response\_type

В ответе придет ошибка 400 и соощение в теле страницы следующего вида:

```bash
{
    "error": "unsupported_grant_type",
    "error_description": "The authorization grant type is not supported by the authorization server.",
    "hint": "Check that all required parameters have been provided",
    "message": "The authorization grant type is not supported by the authorization server."
}
```

**Решение:** указать у response\_type значение = code.

#### [HTTP 401] Неверно указано значение redirect\_uri

В ответе придет ошибка 401 и соощение в теле страницы следующего вида:

```bash
{
    "error": "invalid_client",
    "error_description": "Client authentication failed",
    "message": "Client authentication failed"
}
```

**Решение:** необходимо указать корректное значение redirect\_uri, т.е. один разрешенный callback-адрес из перечня URL перенаправления, который вы передали команде разработки Softline ID. Если у вас несколько разрешенных callback-адресов, то каждый передавать в отдельном запросе авторизации.

#### Ошибка access\_denied

В ответе придет ошибка в get-параметрах **redirect\_uri**:

```bash
/callback?
  state=Eqk5886Ch...
  &session_state=8d0717a9...
  &error=access_denied
  &error_description=The+resource+owner+or+authorization+server+denied+the+request.
  &hint=Unauthenticated&message=The+resource+owner+or+authorization+server+denied+the+request
```

Действия с вашей стороны:

- Если вы используете модуль управления сессией, то см. [отдельную инстркуцию](https://docs.softline.com/ru-ru/id/oidc-session-management-overview).
- В ином случае ошибка обозначает, что пользователь отказался давать доступ к своим данным, то есть, отменил вход. При необходимости повторите запрос авторизации.
