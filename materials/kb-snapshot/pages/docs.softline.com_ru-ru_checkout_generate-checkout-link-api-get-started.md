# Начало работы

- Изучите [документацию по работе с API](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request)
- Получите доступ к API:
  - Если вы используете **Merchant Portal**, то воспользуйтесь разделом [API Ключи](https://docs.softline.com/ru-ru/merchant-portal/api-keys), чтобы создать учетные записи для работы с API для тестовой и боевой среды
  - **В ином случае** обратитесь в службу поддержки для настройки доступа. Обратите внимание, доступ к API в тестовой среде предоставляется отдельно, если вы хотите использовать API в тестовой среде, то уточните это при обращении в службу поддержки
- Настройте [базовые продукты](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-original-product) - свойства этих продуктов будут использоваться как значения по умолчанию для продуктов с динамическими свойствами
- Разработайте на своей стороне:
  - Веб-сервис для получения авторизационного токена через [Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api-overview), если это не было сделано ранее при подключении к другому нашему API
  - Веб-сервис для взаимодействия с [Dynamic Product Checkout API](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request)
