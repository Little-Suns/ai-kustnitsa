# Тестирование работы с Orders API

## Работа с тестовой средой

Вы можете использовать тестовую среду для проверки работы API:

- Если вы используете Merchant Portal, то воспользуйтесь разделом [API Keys](https://docs.softline.com/ru-ru/merchant-portal/api-keys) и создайте учетную запись для работы с API в тестовой среде
- В ином случае обратитесь в службу поддержки для настройки подключения

Работа с тестовой средой **не требует дополнительной авторизации**. Используйте только ту авторизацию, которая предусмотрена для работы с Orders API.

**Справочник адресов для работы с API в тестовой среде**

| Получение токена для авторизации | https://api.ecommerce.softline.com.demoslweb.com/v1/login\_check |
| --- | --- |
| Получение списка заказов | https://api.ecommerce.softline.com.demoslweb.com/v1/order/search |
| Получение заказа | https://api.ecommerce.softline.com.demoslweb.com/v1/order |
| Создание заявки на возврат | [https://api.ecommerce.softline.com.demoslweb.com/v1/order/\[order id\]/refund](https://api.ecommerce.softline.com.demoslweb.com/v1/order/[order%20id]/refund) |

## Примеры запросов в Postman

[Скачать коллекцию запросов](https://api.postman.com/collections/15240180-0b67c35c-4afd-4e6d-9ae5-db22ac057ef1?access_key=PMAT-01HDNAE2B3C6MK0YSKB78AEZ5T)

Для работы с коллекцией:

- Получите доступ к Orders API в тестовой среде
- Импортируйте коллекцию в Postman, для этого укажите ссылку на коллекцию в окне импорта

- Настройте значение переменных окружения (Environment):
  - **Username**, **Password** - введите ваши username и password [для авторизации через Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api-request#login_check-params).
  - **Base API URL** - введите один из URL в соответствии со средой, в которой нужно выполнить запрос:
    - https://api.ecommerce.softline.com.demoslweb.com - тестовая среда
    - https://api.ecommerce.softline.com - боевая среда

    В Postman вы можете создать несколько наборов переменных окружения (например, для тестовой среды и для боевой среды) и переключаться между ними при отправке запроса.
- Выполните запрос **Get token for authentication** (/v1/login\_check) из коллекции и получите token.
- Заполните значение переменной окружения **Token** в Postman полученным значением.

После этого вы можете использовать запросы коллекции.
