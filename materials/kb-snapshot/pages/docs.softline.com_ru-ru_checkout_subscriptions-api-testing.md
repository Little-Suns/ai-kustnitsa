# Тестирование работы с Subscriptions API

## Работа с тестовой средой

Вы можете использовать тестовую среду для проверки работы API:

- Если вы используете Merchant Portal, то воспользуйтесь разделом [API Keys](https://docs.softline.com/ru-ru/merchant-portal/api-keys) и создайте учетную запись для работы с API в тестовой среде
- В ином случае обратитесь в службу поддержки для настройки подключения

Работа с тестовой средой **не требует дополнительной авторизации**. Используйте только ту авторизацию, которая предусмотрена для работы с Subscriptions API.

**Справочник адресов для работы с API в тестовой среде**

| Получение токена для авторизации | https://api.ecommerce.softline.com.demoslweb.com/v1/login\_check |
| --- | --- |
| Получение данных подписки | https://api.ecommerce.softline.com.demoslweb.com/v1/subscription |
| Изменение даты окончания действия подписки | https://api.ecommerce.softline.com.demoslweb.com/v1/subscription/modify\_expiration\_date |
| Изменение активности подписки подписки (отмена и восстановление) | https://api.ecommerce.softline.com.demoslweb.com/v1/subscription/modify\_activity |
| Изменение стоимости продления подписки | [https://api.ecommerce.softline.com.demoslweb.com/v1/subscription/modify_next_billing_price](https://api.ecommerce.softline.com.demoslweb.com/v1/subscription/modify_next_billing_price/) |
| Изменение названия продукта для продления подписки | https://api.ecommerce.softline.com.demoslweb.com/v1/subscription/modify\_next\_product\_name |

## Примеры запросов в Postman

[Скачать коллекцию запросов](https://api.postman.com/collections/15240180-428987b9-237d-42e6-9d3b-4afcd5ffe330?access_key=PMAT-01HDND44ZZD1ZFY0E803HHAWST)

Для работы с коллекцией:

- Получите [доступ к API](https://docs.softline.com/ru-ru/checkout/subscriptions-api-get-started).
- Импортируйте коллекцию в Postman, для этого укажите ссылку на коллекцию в окне импорта.

- Настройте значение переменных окружения (Environment):
  - **Username**, **Password** - введите ваши username и password [для авторизации через Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api-request#login_check-params).
  - **Base API URL** - введите один из URL в соответствии со средой, в которой нужно выполнить запрос:
    - https://api.ecommerce.softline.com.demoslweb.com - тестовая среда
    - https://api.ecommerce.softline.com - боевая среда

    В Postman вы можете создать несколько наборов переменных окружения (например, для тестовой среды и для боевой среды) и переключаться между ними при отправке запроса.
- Выполните запрос **Get token for authentication** (/v1/login\_check) из коллекции и получите token.
- Заполните значение переменной окружения **Token** в Postman полученным значением.

После этого вы можете использовать запросы коллекции.
