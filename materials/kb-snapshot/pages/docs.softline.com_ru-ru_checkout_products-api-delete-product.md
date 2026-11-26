# [DELETE] Удаление продукта

## Описание запроса

```
DELETE /v1/product/[product id]
```

Запрос позволяет удалить продукт.

### Данные для отправки запроса

- Endpoints URL:
  - Боевая среда: https://api.ecommerce.softline.com/v1/product
  - Тестовая среда: https://api.ecommerce.softline.com.demoslweb.com/v1/product
- Метод: **DELETE**
- Авторизация: [с помощью токена](https://docs.softline.com/ru-ru/checkout/authentication-api-overview)

### Параметры в URL запроса

[product id]

required

**Идентификатор продукта**
Вы можете получить его в ответ на запросы:

- [Создание продукта](https://docs.softline.com/ru-ru/checkout/products-api-create#successful-response)
- [Получение списка продуктов](https://docs.softline.com/ru-ru/checkout/products-api-get-list#successful-response)

Пример передачи параметра в URL: /v1/product/123456

### Параметры заголовка

AuthorizationJWT

required

**Авторизационный токен**

- Формат значения: `Bearer [token]`
- Вместо [token] подставьте значение [token](https://docs.softline.com/ru-ru/checkout/authentication-api-request#token), полученное в ответ на запрос к Authentication API.

### Пример запроса

```
DELETE https://api.ecommerce.softline.com/v1/product/123456
```

## Ответ на запрос

В ответ на запрос вы получите код ответа сервера, соответствующий результату обработки.
В зависимости от кода в теле ответа могут присутствовать дополнительные параметры.

### Положительный ответ

При успешной обработке запроса вы получите код ответа сервера **HTTP/1.1 200 OK**.

### Ответ об ошибке

В случае ошибки при обработке запроса вы получите код ответа сервера, соответствующий результату обработки.
В зависимости от кода в теле ответа могут присутствовать дополнительные параметры.

#### Справочник HTTP-кодов ответа сервера при ошибке

| **Код ответа сервера** | **Описание** |
| --- | --- |
| HTTP/1.1 401 Unauthorized | Неуспешная аутентификация.<br>В теле ответа будет передан дополнительный код ошибки (один или несколько). |
| HTTP/1.1 404 Not found | Неверный URL запроса или продукт не найден. Проверьте адрес запроса. В теле ответа может быть передан дополнительный код ошибки (один или несколько). |
| HTTP/1.1 500 Request Error | Ошибка на стороне сервера. Повторите запрос позднее или обратитесь в службу поддержки. |

#### Справочник дополнительных кодов ошибок для HTTP 401

[Справочник этих ошибок](https://docs.softline.com/ru-ru/checkout/authentication-api-token-usage#errors) одинаковый для всех API, которые используют авторизацию по токену.

#### Справочник дополнительных кодов ошибок для HTTP 404

| **Error** | **Message** | **Описание** |
| :---: | --- | --- |
| **1030** | Product not found | Запрос не может быть выполнен. Продукт с переданным id не найден или у вас нет доступа к нему. |

#### Параметры в теле ответа

errors

array [objects]

required

**Список ошибок**

errors / [error object]

/

error

number

required

**Код ошибки**

errors / [error object]

/

message

string

**Описание ошибки**

#### Пример ответа об ошибке

```json
{
"errors": [{
   "error": 1030,
   "message": "Product not found"
  }
]
}
```
