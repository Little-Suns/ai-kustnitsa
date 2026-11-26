# Начало работы

## Основные шаги

- Изучите [документацию по работе с API](https://docs.softline.com/ru-ru/checkout/products-api-overview)
- Получите доступ к API:
  - Если вы используете **Merchant Portal**, то воспользуйтесь разделом [API keys](https://docs.softline.com/ru-ru/merchant-portal/api-keys), чтобы создать учетные записи для работы с API для тестовой и боевой среды
  - **В ином случае** обратитесь в службу поддержки для настройки доступа. Обратите внимание, доступ к API в тестовой среде предоставляется отдельно, если вы хотите использовать API в тестовой среде, то уточните это при обращении в службу поддержки
- Разработайте на своей стороне:
  - Веб-сервис для получения авторизационного токена через [Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api-overview), если это не было сделано ранее при подключении к другому нашему API
  - Веб-сервис для взаимодействия с [Products API](https://docs.softline.com/ru-ru/checkout/products-api-overview)
- Обратитесь в службу поддержки, если необходимы **дополнительные настройки** для создания продуктов:
  - Подключение [нашего способы автоматической отправки продукта покупателю](https://docs.softline.com/ru-ru/checkout/fulfillments-overview#fulfillment-on-Softline-side) (веб-сервис, пул, письмо). Вы можете использовать отдельные способы автоотправки для каждой валюты продажи. Если автоотправка не настроена, то будет использована [самостоятельная отправка](https://docs.softline.com/ru-ru/checkout/fulfillment-on-your-side).
  - Настройки для использования ценовой модели [One price](https://docs.softline.com/ru-ru/checkout/products-api-prices#one-price)
    При подключении к API через Merchant Portal эта настройка будет включена автоматически. Если вы подключаетесь через службу поддержки, то эту настройку надо сделать дополнительно.

## Данные для подключения

Для работы с API предоставляются данные:

- **Username** и **password**, для авторизации через [Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api-overview), если это не было сделано ранее при подключении к другому нашему API
