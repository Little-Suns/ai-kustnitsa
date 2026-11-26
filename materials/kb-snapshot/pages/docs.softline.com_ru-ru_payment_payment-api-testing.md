# Тестирование работы с Payments API

## Работа с тестовой средой

Вы можете использовать тестовую среду для проверки работы API.

Для работы с тестовой средой необходимы доступ к Payments API в тестовой среде. Обратитесь в службу поддержки для настройки.

Работа с тестовой средой **не требует дополнительной авторизации**. Используйте только ту авторизацию, которая предусмотрена для работы с Payments API.

**Справочник адресов для работы с API в тестовой среде**

| Получение токена для авторизации | https://api.ecommerce.softline.com.demoslweb.com/v1/login\_check |
| --- | --- |
| Создание платежа | https://api.ecommerce.softline.com.demoslweb.com/v1/payment |
| Проведение автоплатежа | https://api.ecommerce.softline.com.demoslweb.com/v1/payment/recurring |

## Примеры запросов в Postman

[Скачать коллекцию запросов](https://api.postman.com/collections/15240180-8bd94a16-6b9e-44ab-ac7e-0b8af5c64803?access_key=PMAT-01HDNDP58FQ72SYFXQ5TPVNG7B)

Для работы с коллекцией:

- Получите доступ к API в тестовой среде.
- Импортируйте коллекцию в Postman, для этого укажите ссылку на коллекцию в окне импорта.

Настройте значение переменных окружения (Environment):

- **Username**, **Password** - введите ваши username и password для [авторизации через Authentication API](https://docs.softline.com/ru-ru/payment/authentication-api-overview).
- **Base API URL** - введите один из URL в соответствии со средой, в которой нужно выполнить запрос:
  - https://api.ecommerce.softline.com.demoslweb.com - тестовая среда
  - https://api.ecommerce.softline.com - боевая среда

  В Postman вы можете создать несколько наборов переменных окружения (например, для тестовой среды и для боевой среды) и переключаться между ними при отправке запроса.
- Выполните запрос **Get token for authentication** (/v1/login\_check) из коллекции и получите token.
- Заполните значение переменной окружения **Token** в Postman полученным значением.

После этого вы можете использовать запросы коллекции.

## Тестовые платежные средства

[Открыть справочник](https://docs.softline.com/ru-ru/payment/references-payment-resources)
