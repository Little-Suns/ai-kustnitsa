# Документация по интеграции

С помощью API вы можете расширить возможности управления, которые вам предлагает Merchant Portal.

### Authentication API

Получение авторизационного токена для работы с другими API.
[Подробнее](https://docs.softline.com/ru-ru/checkout/authentication-api-overview)

### Products API

Создание и управление продуктами в каталоге, включая настройку цен, подписок, дополнительных продуктов и т.п.
[Подробнее](https://docs.softline.com/ru-ru/checkout/products-api-overview)

### Dynamic Product Checkout API

Создание специальных ссылок на покупку, с передачей характеристик продуктов и данных покупателя для предзаполнения в корзине.
[Подробнее](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-overview)

### Promotions API

Предоставление покупателям скидок на продукты (мгновенно применяемые скидки, скидки с активацией по промокоду).
[Подробнее](https://docs.softline.com/ru-ru/checkout/promotions-api-overview)

### Orders API

Получение информации о заказе по его номеру и другим характеристикам. Создание заявок на возврат.
[Подробнее](https://docs.softline.com/ru-ru/checkout/orders-api)

### Subscriptions API

Управление подписками покупателей в заказах. Получение информации, изменение, отмена, восстановление подписки.
[Подробнее](https://docs.softline.com/ru-ru/checkout/subscriptions-api-overview)

## Дополнительные инструменты

### Webhook-оповещения

Отправка оповещений вашему веб-сервису о событиях с заказами и подписками.
[Подробнее](https://docs.softline.com/ru-ru/checkout/webhooks-overview)

## Список разделов

Подробнее смотрите в разделах:

- [Authentication API](https://docs.softline.com/ru-ru/checkout/authentication-api)
  - [Обзор возможностей](https://docs.softline.com/ru-ru/checkout/authentication-api-overview)
  - [Начало работы](https://docs.softline.com/ru-ru/checkout/authentication-api-get-started)
  - [\[POST\] Получение токена](https://docs.softline.com/ru-ru/checkout/authentication-api-request)
  - [Применение токена](https://docs.softline.com/ru-ru/checkout/authentication-api-token-usage)
  - [Тестирование](https://docs.softline.com/ru-ru/checkout/authentication-api-testing)
- [Products API](https://docs.softline.com/ru-ru/checkout/products-api)
  - [Обзор возможностей](https://docs.softline.com/ru-ru/checkout/products-api-overview)
  - [Начало работы](https://docs.softline.com/ru-ru/checkout/products-api-get-started)
  - [\[POST\] Создание продукта](https://docs.softline.com/ru-ru/checkout/products-api-create-product)
  - [\[PATCH\] Изменение продукта](https://docs.softline.com/ru-ru/checkout/products-api-patch-product)
  - [\[GET\] Получение списка продуктов](https://docs.softline.com/ru-ru/checkout/products-api-get-list)
  - [\[GET\] Получение продукта](https://docs.softline.com/ru-ru/checkout/products-api-get-product)
  - [\[DELETE\] Удаление продукта](https://docs.softline.com/ru-ru/checkout/products-api-delete-product)
  - [Руководства](https://docs.softline.com/ru-ru/checkout/products-api-guides)
  - [Тестирование](https://docs.softline.com/ru-ru/checkout/products-api-testing)
- [Dynamic Product Checkout API](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api)
  - [Обзор возможностей](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-overview)
  - [Начало работы](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-get-started)
  - [Настройка базового продукта](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-original-product)
  - [\[POST\] Генерация ссылки на покупку](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request)
  - [Виджет кнопки Купить](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-widget)
  - [Руководства](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-guides)
  - [Тестирование](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-testing)
- [Promotions API](https://docs.softline.com/ru-ru/checkout/promotions-api)
  - [Обзор возможностей](https://docs.softline.com/ru-ru/checkout/promotions-api-overview)
  - [Начало работы](https://docs.softline.com/ru-ru/checkout/promotions-api-get-started)
  - [\[POST\] Создание промоакции](https://docs.softline.com/ru-ru/checkout/promotions-api-create-promotion)
  - [\[PATCH\] Изменение промоакции](https://docs.softline.com/ru-ru/checkout/promotions-api-patch-promotion)
  - [\[GET\] Получение списка промоакций](https://docs.softline.com/ru-ru/checkout/promotions-api-get-list)
  - [\[GET\] Получение промоакции](https://docs.softline.com/ru-ru/checkout/promotions-api-get-promotion)
  - [\[POST\] Получение статистики промоакции](https://docs.softline.com/ru-ru/checkout/promotions-api-get-statistics)
  - [\[DELETE\] Удаление промоакции](https://docs.softline.com/ru-ru/checkout/promotions-api-delete-promotion)
  - [Руководства](https://docs.softline.com/ru-ru/checkout/promotions-api-guides)
  - [Тестирование](https://docs.softline.com/ru-ru/checkout/promotions-api-testing)
- [Orders API](https://docs.softline.com/ru-ru/checkout/orders-api)
  - [Обзор возможностей](https://docs.softline.com/ru-ru/checkout/orders-api-overview)
  - [Начало работы](https://docs.softline.com/ru-ru/checkout/orders-api-get-started)
  - [\[POST\] Получение списка заказов](https://docs.softline.com/ru-ru/checkout/orders-api-get-list)
  - [\[GET\] Получение заказа](https://docs.softline.com/ru-ru/checkout/orders-api-get-order)
  - [\[POST\] Создание заявки на возврат](https://docs.softline.com/ru-ru/checkout/orders-api-create-refund-request)
  - [Тестирование](https://docs.softline.com/ru-ru/checkout/orders-api-testing)
- [Subscriptions API](https://docs.softline.com/ru-ru/checkout/subscriptions-api)
  - [Обзор возможностей](https://docs.softline.com/ru-ru/checkout/subscriptions-api-overview)
  - [Начало работы](https://docs.softline.com/ru-ru/checkout/subscriptions-api-get-started)
  - [\[GET\] Получение данных подписки](https://docs.softline.com/ru-ru/checkout/subscriptions-api-get-subscription)
  - [\[POST\] Изменение даты окончания действия подписки](https://docs.softline.com/ru-ru/checkout/subscriptions-api-modify-expiration-date)
  - [\[POST\] Изменение активности подписки подписки (отмена и восстановление)](https://docs.softline.com/ru-ru/checkout/subscriptions-api-modify-activity)
  - [\[POST\] Изменение стоимости продления подписки](https://docs.softline.com/ru-ru/checkout/subscriptions-api-modify-next-billing-price)
  - [\[POST\] Изменение названия продукта для продления подписки](https://docs.softline.com/ru-ru/checkout/subscriptions-api-modify-next-product-name)
  - [Тестирование](https://docs.softline.com/ru-ru/checkout/subscriptions-api-testing)
- [Webhooks](https://docs.softline.com/ru-ru/checkout/webhooks)
  - [Обзор возможностей](https://docs.softline.com/ru-ru/checkout/webhooks-overview)
  - [Начало работы](https://docs.softline.com/ru-ru/checkout/webhooks-get-started)
  - [\[POST\] Отправка webhook-оповещения](https://docs.softline.com/ru-ru/checkout/webhooks-request)
  - [Справочник событий](https://docs.softline.com/ru-ru/checkout/webhooks-events)
  - [Примеры](https://docs.softline.com/ru-ru/checkout/webhooks-examples)
  - [Тестирование](https://docs.softline.com/ru-ru/checkout/webhooks-testing)
