# Начало работы

## Основные шаги

- Изучите [документацию по работе с API](https://docs.softline.com/ru-ru/checkout/subscriptions-api-overview)
- Получите доступ к API:
  - Если вы используете **Merchant Portal**, то воспользуйтесь разделом [API keys](https://docs.softline.com/ru-ru/merchant-portal/api-keys), чтобы создать учетные записи для работы с API для тестовой и боевой среды
  - **В ином случае** обратитесь в службу поддержки для настройки доступа. Обратите внимание, доступ к API в тестовой среде предоставляется отдельно, если вы хотите использовать API в тестовой среде, то уточните это при обращении в службу поддержки
- Вам будут предоставлены данные для подключения
- Разработайте на своей стороне:
  - Веб-сервис для получения авторизационного токена через [Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api-overview), если это не было сделано ранее при подключении к другому нашему API
  - Веб-сервис для взаимодействия с [Subscriptions API](https://docs.softline.com/ru-ru/checkout/subscriptions-api-overview)

Для работы с API вам понадобятся идентификаторы подписок. Вы можете получить их из следующих источников:

- [Webhooks](https://docs.softline.com/ru-ru/checkout/webhooks) ([subscription.id](https://docs.softline.com/ru-ru/checkout/webhooks-request#subscription-id))
- [Orders API](https://docs.softline.com/ru-ru/checkout/orders-api)

## Данные для подключения

Для работы с API предоставляются данные:

- **Username** и **password**, для авторизации через [Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api-overview), если это не было сделано ранее при подключении к другому нашему API
