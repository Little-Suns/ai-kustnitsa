# Справочник событий для webhook-оповещений

[Выполнение заказа](https://docs.softline.com/ru-ru/checkout/order-fulfillments)

| **Событие** | **Softline Checkout** |
| --- | --- |
| **order.created** | Заказ создан |
| **order.payment.succeeded** | Заказ оплачен |
| **order.payment.failed** | Ошибка оплаты |
| **product.delivered** | Покупателю [отправлена лицензия на продукт](https://docs.softline.com/ru-ru/checkout/order-fulfillments). Продукт доставлен |
| **product.returned** | Выполнен [возврат](https://docs.softline.com/ru-ru/checkout/refund-orders) лицензии на продукт (включая опротестование платежа, chargeback) |
| **subscription.cancelled** | [Отменена подписка](https://docs.softline.com/ru-ru/checkout/renewal-ar-how-it-works#cancellation) с автоматическим продлением (AR / AR Trial) или с продлением вручную (PMR). Оповещение о событии всегда отправляется только по заказу, который инициировал подписку, и не зависит от наличия заказов на продление этой подписки |
| **subscription.restored** | [Восстановлена подписка](https://docs.softline.com/ru-ru/checkout/renewal-ar-how-it-works#reactivation) с автоматическим продлением (AR / AR Trial). Оповещение о событии всегда отправляется только по заказу, который инициировал подписку, и не зависит от наличия заказов на продление этой подписки |
| **subscription.renewal\_offer\_order\_accepted** | Покупатель согласился на скидку вместо отмены подписки, предложение [Stay Subscribed Offer](https://docs.softline.com/ru-ru/checkout/renewal-ar-sso) принято |
| **subscription.renewal\_offer\_order\_cancelled** | Покупатель отменил подписку после того, как согласился на [Stay Subscribed Offer](https://docs.softline.com/ru-ru/checkout/renewal-ar-sso) (отправляется, только если подписка была отменена и при этом на следующее продление действовала скидка) |
