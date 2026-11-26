# Тестирование работы с Dynamic Product Checkout API

## Работа с тестовой средой

Вы можете использовать тестовую среду для проверки работы API:

- Если вы используете Merchant Portal, то воспользуйтесь разделом [API Keys](https://docs.softline.com/ru-ru/merchant-portal/api-keys) и создайте учетную запись для работы с API в тестовой среде
- В ином случае обратитесь в службу поддержки для настройки подключения

Работа с тестовой средой **не требует дополнительной авторизации**. Используйте только ту авторизацию, которая предусмотрена для работы с API.

**Справочник адресов для работы с API в тестовой среде**

| Получение токена для авторизации | https://api.ecommerce.softline.com.demoslweb.com/v1/login\_check |
| --- | --- |
| Генерация ссылки на покупку | https://api.ecommerce.softline.com.demoslweb.com/v1/generate\_buy\_link |

## Примеры запросов в Postman

[Скачать коллекцию запросов](https://api.postman.com/collections/15240180-41bbfb75-0313-489c-89db-e41f59798cf3?access_key=PMAT-01HDN8TRNK556M18M10237CTJC)

Для работы с коллекцией:

- Получите доступ к API.
- Импортируйте коллекцию в Postman, для этого укажите ссылку на коллекцию в окне импорта.

- Настройте значение переменных окружения (Environment):
  - **Username**, **Password** - введите ваши username и password [для авторизации через Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api-request#request-description).
  - **Base API URL** - введите один из URL в соответствии со средой, в которой нужно выполнить запрос:
    - https://api.ecommerce.softline.com.demoslweb.com - тестовая среда
    - https://api.ecommerce.softline.com - боевая среда

    В Postman вы можете создать несколько наборов переменных окружения (например, для тестовой среды и для боевой среды) и переключаться между ними при отправке запроса.
- Выполните запрос **Get token for authentication** (/v1/login\_check) из коллекции и получите token.
- Заполните значение переменной окружения **Token** в Postman полученным значением.

После этого вы можете использовать запросы коллекции.

## Тестирование отдельных кейсов

- [Как протестировать работу подписок](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-renewal#testing)
