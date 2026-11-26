# Тестирование работы с Products API

## Работа с тестовой средой

Вы можете использовать тестовую среду для проверки работы API:

- Если вы используете Merchant Portal, то воспользуйтесь разделом [API Keys](https://docs.softline.com/ru-ru/merchant-portal/api-keys) и создайте учетную запись для работы с API в тестовой среде
- В ином случае обратитесь в службу поддержки для настройки подключения

Работа с тестовой средой **не требует дополнительной авторизации**. Используйте только ту авторизацию, которая предусмотрена для работы с API.

**Справочник адресов для работы с API в тестовой среде**

| Получение токена для авторизации | POST | https://api.ecommerce.softline.com.demoslweb.com/v1/login\_check |
| --- | --- | --- |
| Создание продукта | POST | https://api.ecommerce.softline.com.demoslweb.com/v1/product |
| Изменение продукта | PATCH | https://api.ecommerce.softline.com.demoslweb.com/v1/product |
| Получение списка продуктов | GET | https://api.ecommerce.softline.com.demoslweb.com/v1/product |
| Получение продукта | GET | https://api.ecommerce.softline.com.demoslweb.com/v1/product |
| Удаление продукта | DELETE | https://api.ecommerce.softline.com.demoslweb.com/v1/product |

## Примеры запросов в Postman

[Скачать коллекцию запросов](https://api.postman.com/collections/15240180-03f89e07-32e2-46e8-b34b-2aebae4e386d?access_key=PMAT-01HDNCJ1YEPPPY311QMH7BJF0G)

Для работы с коллекцией:

- Получите доступ к API
- Импортируйте коллекцию в Postman, для этого укажите ссылку на коллекцию в окне импорта

- Настройте значение переменных окружения (Environment):
  - **Username**, **Password** - введите ваши username и password [для авторизации через Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api-request#request-description)
  - **Base API URL** - введите один из URL в соответствии со средой, в которой нужно выполнить запрос:
    - https://api.ecommerce.softline.com.demoslweb.com - тестовая среда
    - https://api.ecommerce.softline.com - боевая среда

    В Postman вы можете создать несколько наборов переменных окружения (например, для тестовой среды и для боевой среды) и переключаться между ними при отправке запроса
- Выполните запрос **Get token for authentication** (/v1/login\_check) из коллекции и получите token
- Заполните значение переменной окружения **Token** в Postman полученным значением

После этого вы можете использовать запросы коллекции.
