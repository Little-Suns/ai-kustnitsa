# Подписки с автоматическим продлением (AR)

## Обзор возможностей

**Подписка на продление** позволяет покупателю регулярно приобретать продление для ранее купленного им продукта с ограниченным сроком действия. Срок действия продукта – это период, в течение которого покупатель может использовать приобретенный продукт. Например, 30 дней, 3 месяца, 1 год.

При подписке с **автоматическим продлением** **(** **AR, Auto Renewal)** создание и оплата заказа на продление выполняются автоматически. Узнайте, [как это работает](https://docs.softline.com/ru-ru/checkout/renewal-ar-how-it-works).

## Особенности работы

| Настройка подписки для продукта | Через [Merchant Portal](https://docs.softline.com/ru-ru/merchant-portal/products-renewal) или [Products API](https://docs.softline.com/ru-ru/checkout/products-api-overview) |
| --- | --- |
| Создание подписки | Подписка создается по факту оплаты заказа на продукт с подпиской.<br>От покупателя требуется согласие на подписку |
| [Бесплатный пробный период](https://docs.softline.com/ru-ru/checkout/renewal-ar-trial) | Доступно |
| [Заморозка цены на первое продление](https://docs.softline.com/ru-ru/checkout/renewal-ar-how-it-works#price-freeze) | Доступно |
| Оплата подписки | Платежный метод должен поддерживать автоматические платежи |
| Создание заказа на продление | Выполняется автоматически |
| Оплата заказа на продление | Выполняется автоматически |
| Получение информации о продлении через API | Доступно вам через [Webhooks](https://docs.softline.com/ru-ru/checkout/webhooks-request#subscription), [Orders API](https://docs.softline.com/ru-ru/checkout/orders-api), [Subscriptions API](https://docs.softline.com/ru-ru/checkout/subscriptions-api-get-subscription) |
| Просмотр информации о продлении | Доступно покупателю на странице заказа-инициатора подписки |
| Управление подпиской | Доступно покупателю на странице заказа-инициатора подписки<br>Доступно вам через [Subscriptions API](https://docs.softline.com/ru-ru/checkout/subscriptions-api-overview) |
| [Предложение скидки вместо отмены подписки](https://docs.softline.com/ru-ru/checkout/renewal-ar-sso) (Stay Subscribed Offer) | Доступно |
| Отмена продления | Доступно |
| Восстановление продления после отмены | Доступно |
