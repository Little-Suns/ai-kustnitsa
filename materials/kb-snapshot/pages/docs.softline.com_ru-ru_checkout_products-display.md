# Отображение продуктов в корзине

## Обзор возможностей

После того, как покупатель переходит по ссылке на покупку, ему открывается страница корзины, в которою добавлен продукт. У этого продукта покупатель видит следующие свойства:

- **Название**
- **Пояснение к названию (подзаголовок)**
  Отображается рядом с названием, может быть [скрыт](https://docs.softline.com/ru-ru/checkout/products-api-create-product#display_settings-hide_name). Не используется для [продуктов с динамическими характеристиками](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-overview)
- **Описание**
  Открывается в модальном окне при нажатии на иконку рядом с названием продукта
- **Изображение**
- **Комментарии к продукту**
  К продукту можно отобразить до 6 комментариев
- **Опция согласия с автопродлением**
  Отображается, если для продукта доступна [подписка с автопродлением](https://docs.softline.com/ru-ru/checkout/renewal-ar-overview)
- **Цена за единицу**
  Может быть скрыта у бесплатных продуктов (подарков, [продуктов с пробным периодом](https://docs.softline.com/ru-ru/checkout/renewal-ar-trial))
- **Количество**
  Поле для изменения количества продукта. Может быть [скрыто](https://docs.softline.com/ru-ru/checkout/products-api-create-product#display_settings-hide_item_quantity)
- **Иконка для удаления продукта из корзины**
  Может отсутствовать у продуктов, которые нельзя удалить (например, у [обязательных дополнительных продуктов](https://docs.softline.com/ru-ru/checkout/cross-sell), [продуктов с динамическими характеристиками](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-overview))
- **Информация о скидке** (процент скидки, стоимость продукта без скидки)
  Отображается, если к продукту была применена скидка (например, с помощью [промоакции](https://docs.softline.com/ru-ru/checkout/promotions-overview))
- **Итоговая стоимость продукта**
  Это цена за единицу продукта, умноженная на количество продукта в корзине. В итоговой стоимости также учитывается скидка, VAT. Может быть отображена в формате «[за месяц](https://docs.softline.com/ru-ru/checkout/products-prices#price-per-month)»

Текстовые элементы могут быть локализованы и отображены на том же языке, что и интерфейс корзины.

Вы можете управлять свойствами продукта с помощью портала, [Products API](https://docs.softline.com/ru-ru/checkout/products-api-overview), [Dynamic Product Checkout API](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-overview). Узнайте [подробнее об отличиях в возможностях](https://docs.softline.com/ru-ru/checkout/products-overview#features-comparison) этих инструментов управления.

## Комментарии к продукту

Для продукта в корзине может отображаться несколько комментариев.

- Опциональная возможность. Каждый комментарий отображается только если он заполнен для продукта.
- Комментарий связан с продуктом, то есть у разных продуктов вы можете настроить индивидуальные комментарии.
- Комментарии могут отображаться:
  - После пояснения к названию продукта в корзине (5 шт).
  - Внизу страницы корзины (1 шт).
- Есть возможность показывать комментарий в зависимости от наличия или отсутствия возможности подписки с автопродлением у продукта.
- Текст комментария может содержать html форматирование.
- Текст может быть локализован и отображен на том же языке, что и интерфейс корзины.

Вы можете управлять комментариями продукта с помощью [Products API](https://docs.softline.com/ru-ru/checkout/products-api-overview). Обратите внимание, изменения могут отображаться в корзине с задержкой до 30 минут из-за кеширования данных.

Порядок отображения комментариев **после пояснения к названию продукта в корзине** (в скобках указано название параметра, через который комментарий управляется в [Products API](https://docs.softline.com/ru-ru/checkout/products-api-overview)):

- **Верхний комментарий** ([comment_for_product_top](https://docs.softline.com/ru-ru/checkout/products-api-create-product#localization_values-comment_for_product_top)).
- **Средний комментарий** ([comment_for_product_middle](https://docs.softline.com/ru-ru/checkout/products-api-create-product#localization_values-comment_for_product_middle)).
- Комментарий в зависимости от вида продления:
  - **Комментарий для автопродления** ([comment_for_product_for_AR](https://docs.softline.com/ru-ru/checkout/products-api-create-product#localization_values-comment_for_product_for_AR)) отображается, если для продукта доступна подписка с автоматическим продлением, и включена опция согласия с автопродлением (или автопродление является обязательным). Текст комментария отображается после опции согласия.
  - **Комментарий для продления вручную** ([comment_for_product_for_MR](https://docs.softline.com/ru-ru/checkout/products-api-create-product#localization_values-comment_for_product_for_MR)) отображается во всех остальных случаях, в том числе, когда для продукта не настроена подписка.
- **Нижний комментарий** ([comment_for_product_bottom](https://docs.softline.com/ru-ru/checkout/products-api-create-product#localization_values-comment_for_product_bottom))

**В нижней части страницы** корзины может быть отображен дополнительный комментарий к продукту ([comment_for_cart](https://docs.softline.com/ru-ru/checkout/products-api-create-product#localization_values-comment_for_cart)). Обратите внимание, комментарий внизу страницы визуально не имеет ассоциаций с одним из продуктов в корзине. Вам нужно сформулировать его текст так, чтобы у покупателя было понимание, к чему он относится.
