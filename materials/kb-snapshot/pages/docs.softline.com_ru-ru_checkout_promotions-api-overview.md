# Promotions API

## Обзор возможностей

**Промоакции** позволяют вам предложить покупателям скидки на ваши продукты.

Способ, которым покупатель получит скидку, зависит от **типа промоакции**:

- **Скидка** - в этом случае скидка применяется к продукту автоматически, сразу при добавлении продукта в корзину.
- **Промокод (купон)** - в этом случае скидка применяется к продукту в результате активации промокода в корзине.

Область применения скидки зависит от **скидочной модели промоакции**:

- **Общая скидка на все ваши продукты** - промоакция действует на все ваши продукты при этом процент скидки будет одинаковым для всех. Если в течение действия вы добавите новые продукты, то скидка автоматически подействует и на них.
- **Общая скидка только на определенные ваши продукты** - промоакция действует только на привязанные к ней продукты, процент скидки одинаковый для всех продуктов-участников.
- **Индивидуальные скидки** - промоакция действует только на привязанные к ней продукты, процент скидки назначается индивидуально для каждого продукта-участника.

Узнайте подробнее о том, [как работают промоакции](https://docs.softline.com/ru-ru/checkout/promotions-overview).

## Список запросов

Используйте API, чтобы:

- [Создать промоакцию](https://docs.softline.com/ru-ru/checkout/promotions-api-create-promotion)
  POST /v1/promotion
- [Изменить промоакцию](https://docs.softline.com/ru-ru/checkout/promotions-api-patch-promotion)
  PATCH /v1/promotion/[promotion id]
- [Получить список промоакций](https://docs.softline.com/ru-ru/checkout/promotions-api-get-list)
  GET /v1/promotion
- [Получить данные промоакции](https://docs.softline.com/ru-ru/checkout/promotions-api-get-promotion)
  GET /v1/promotion/[promotion id]
- [Получить статистику применения промоакции](https://docs.softline.com/ru-ru/checkout/promotions-api-get-statistics)
  POST /v1/promotion/statistics/
- [Удалить промоакцию](https://docs.softline.com/ru-ru/checkout/promotions-api-delete-promotion)
  DELETE /v1/promotion/[promotion id]

Вы также можете управлять промоакциями через [Merchant Portal](https://docs.softline.com/ru-ru/merchant-portal/promotions-overview).

## Архив версий

Документация к предыдущей версии API для управления промокодами (купонами) доступна по ссылке ниже.

Эта версия находится в архиве и более не обновляется.

[Coupons API (XML version)](https://docs.softline.com/storage/uploads/desktop@2x/Coupons-API-XML-version_uid_632182224f9f7.pdf)
