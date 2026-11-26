# Получение информации по заказам на динамические продукты

**Заказы** на динамические продукты отображаются также, как и обычные заказы и доступны вам:

- В [отчетах](https://docs.softline.com/ru-ru/merchant-portal/reports-overview) через Merchant Portal
- На портале [ESupport](https://docs.softline.com/ru-ru/checkout/view-orders)
- Через [Order API](https://docs.softline.com/ru-ru/checkout/orders-api)
- В [webhook-оповещениях](https://docs.softline.com/ru-ru/checkout/webhooks-request#additional_data)

Помимо этого, в webhook-оповещениях вы можете получить **идентификатор корзины** в параметре [external_id](https://docs.softline.com/ru-ru/checkout/webhooks-request#external_id). Этот идентификатор совпадает с тем, который вы получаете в ссылке на покупку в ответе на запрос к Dynamic Product Checkout API (dynamic cart id в параметре [buy_link](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#buy_link)).
