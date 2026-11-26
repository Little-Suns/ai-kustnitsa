# Orders API

## Обзор возможностей

С помощью Orders API вы можете получать информацию о заказах, созданных через вашу корзину, и совершать действия с ними. Используйте API, чтобы:

- [Получить список идентификаторов заказов, отвечающих условиям](https://docs.softline.com/ru-ru/checkout/orders-api-get-list)
  POST /v1/order/search
- [Получить данные заказа](https://docs.softline.com/ru-ru/checkout/orders-api-get-order)
  GET /v1/order/[order id]
- [Создать заявку на возврат](https://docs.softline.com/ru-ru/checkout/orders-api-create-refund-request)
  POST /v1/order/[order id]/refund/

> В этом разделе описана новая версия протокола в формате JSON. Предыдущая версия (XML) является устаревшей и более не обновляется. Если вы работаете через старый протокол, то рекомендуем обновить подключение. Если вам нужна документация для старой версии протокола, то обратитесь в нашу службу поддержки.
