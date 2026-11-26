# [GET] Получение данных пользователя

## Описание запроса

**Endpoint:** *https://{instance}/api/v1/auth/user*

**Метод**: GET

**Scopes**: *auth.data.personal.get ([подробнее](https://docs.softline.com/ru-ru/id/oAuth2-scopes))*

**Аутентификация**: требуется передать токен доступа в заголовке *Authorization: Bearer* {*access\_token*}.

## Ответ на запрос

### Положительный ответ

Этот ответ содержит общие данные авторизованного пользователя в формате JSON.

#### Пример ответа

```
{
  "success": true,
  "data": {
    "user_id": 15830346,
    "idm_code": "ru",
    "uid": "67a78b3f-871d-4479-99db-8341ed97346e",
    "email": "email@host.com",
    "country_code": "ru",
    "active": 1,
    "confirmed": 1,
    "forced": 0,
    "reg_source": "idm",
    "personal_data": {
      "fax": null,
      "city": "Город",
      "region": "Регион",
      "country": "Россия",
      "lastname": "Фамилия",
      "timezone": "+05:00",
      "azure_upn": "email@host.com",
      "firstname": "Имя",
      "middlename": "Отчество",
      "mobile_phone": "4574",
      "contact_phone": "+7(123) 123-12-31",
      "additional_fax": null,
      "azure_lastname": "Lastname",
      "azure_firstname": "Firstname",
      "additional_contact_phone": null
    }
  }
}
```
