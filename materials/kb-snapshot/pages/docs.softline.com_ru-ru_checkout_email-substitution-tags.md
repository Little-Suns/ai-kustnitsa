# Теги подстановки для писем

Теги подстановки можно использовать в [шаблоне письма с лицензией](https://docs.softline.com/ru-ru/checkout/emails#license-information).

| **Тег подстановки** | **Подставляемые данные** |
| --- | --- |
| {KEY} | Лицензионная информация для продукта в заказе, полученная от вашего веб-сервиса / из пула.<br>**Обязательно используйте** этот тег подстановки в шаблоне для этих методов электронной доставки, чтобы покупатель получил лицензионную информацию в письме. |
| {PARENT\_KEY} | Лицензионная информация из родительского заказа (для дочерних заказов, созданных по [подписке с автопродлением лицензии](https://docs.softline.com/ru-ru/checkout/renewal-ar-overview)) |
| {ORDER\_ID} | Номер заказа |
| {PRICEGROUP\_ID} | Идентификатор продукта |
| {PROGRAM\_NAME} | Полное название продукта (название и пояснение к названию для продукта, при управлении продуктом через Product API передается в параметрах [name](https://docs.softline.com/ru-ru/checkout/products-api-create-product#name), [family_name](https://docs.softline.com/ru-ru/checkout/products-api-create-product#family_name)) |
| {PROGRAM\_SHORT} | Только название продукта (при управлении продуктом через Product API передается в параметре [family_name](https://docs.softline.com/ru-ru/checkout/products-api-create-product#family_name)) |
| {QUANTITY} | Количество единиц продукта в заказе |
| {PRICE\_ONE\_DUPLICATE} | Цена одной единицы продукта |
| {PRICE\_ALL\_DUPLICATES} | Цена за все единицы продукта в заказе |
| {FULLNAME} | Имя и фамилия покупателя |
| {FNAME} | Имя покупателя |
| {LNAME} | Фамилия покупателя |
| {LICENSE\_FOR} | [Данные лица, которое будет владельцем продукта](https://docs.softline.com/ru-ru/checkout/checkout-page-overview#fill-customer-details) (может отличаться от данных покупателя).<br><br>Вместо тега в письмо будет подставлен блок данных (фамилия, имя, емейл, телефон, данные компании для юридических лиц). |
| {EMAIL} | E-mail покупателя |
| {COUNTRY} | Страна доставки |
| {CITY} | Город доставки |
| {ZIP} | Почтовый индекс |
| {ADDRESS} | Адрес покупателя |
| {PHONE} | Телефон покупателя |
| {COMPANY} | Компания покупателя |
| {URL} | URL страницы с инструкцией по установке продукта (при управлении продуктом через Product API передается в параметре [url_to_instructions](https://docs.softline.com/ru-ru/checkout/products-api-create-product#url_to_instructions)) |
| {URL\_FULL} | URL ссылки на скачивание продукта (при управлении продуктом через Product API передается в параметре [url_to_download](https://docs.softline.com/ru-ru/checkout/products-api-create-product#url_to_download)) |
| {DATE} | Текущая дата |
| {ADDINFO\_TEXT} | Текст из добавочного поля, которое покупатель заполняет при оформлении заказа на продукт. Это поле настраивается через службу поддержки |
