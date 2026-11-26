# Начало работы

## Основные шаги

- Изучите [документацию по работе с API](https://docs.softline.com/ru-ru/checkout/orders-api-overview)
- Получите доступ к API:
  - Если вы используете **Merchant Portal**, то воспользуйтесь разделом [API keys](https://docs.softline.com/ru-ru/merchant-portal/api-keys), чтобы создать учетные записи для работы с API для тестовой и боевой среды
  - **В ином случае** обратитесь в службу поддержки для настройки доступа. Обратите внимание, доступ к API в тестовой среде предоставляется отдельно, если вы хотите использовать API в тестовой среде, то уточните это при обращении в службу поддержки
- Вам будут предоставлены данные для подключения
- Разработайте на своей стороне:
  - Веб-сервис для получения авторизационного токена через [Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api-overview), если это не было сделано ранее при подключении к другому нашему API
  - Веб-сервис для взаимодействия с [Orders API](https://docs.softline.com/ru-ru/checkout/orders-api-overview)

## Данные для подключения

Для работы с API предоставляются данные:

- **Username** и **password**, для авторизации через [Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api-overview), если это не было сделано ранее при подключении к другому нашему API
