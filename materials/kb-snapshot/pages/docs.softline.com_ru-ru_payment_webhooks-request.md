# [POST] Отправка webhook-оповещения

## Описание запроса

Оповещение отправляется по факту наступления [события](https://docs.softline.com/ru-ru/checkout/webhooks-events) с платежом (или с родительским заказом в [сценарии покупки через корзину с последующими автоплатежами](https://docs.softline.com/ru-ru/payment/auto-payments-with-checkout-use-case)).

В запросе по платежу передаются:

- Подпись сообщения
- Общая информация о платеже/заказе
- Данные покупателя
- Основные данные платежа/продукта
- Информация об оплате
- *(Опционально)* Дополнительные параметры платежа/заказа
- *(Опционально)* Данные по возврату

> Если оповещение отправляется по **сценарию покупки через корзину с последующими автоплатежами**, то в запросе будут заполнены соответствующие данные о продукте/корзине. См. [описание формата в документации Checkout](https://docs.softline.com/ru-ru/checkout/webhooks-request).

## Описание запроса

Характеристики запроса:

- Метод: **POST**
- Формат: **JSON**
- Кодировка: **UTF-8**

### Параметры заголовка

content-type

string

required

**MIME-тип данных**

Должен быть равен "application/json".

signature

string

required

**Подпись webhook-оповещения** Проверка подписи позволит подтвердить, что оповещение отправлено Softline.

Формат подписи: hash, сгенерированный по алгоритму SHA-512, от строки:

```
[secret key];[event];[order_id];[create_date];[payment_method];[currency];[customer.email]
```

где:

- secret key - создается при [подключении webhook-оповещений для события](https://docs.softline.com/ru-ru/payment/webhooks-get-started).
- event; order\_id; create\_date; payment\_method; currency; customer.email - значения соответствуют значениям аналогичных параметров в уведомлении.

См. [пример генерации подписи](https://docs.softline.com/ru-ru/payment/webhooks-examples#signature).

### Параметры в теле запроса

event

string

required

**Код события**, по которому отправлено оповещение
Значение кодов см. в [справочнике](https://docs.softline.com/ru-ru/payment/webhooks-events).

event\_date

string

required

**Дата и время события**, по которому отправлено webhook-оповещение

Формат: YYYY-MM-DDThh:mm:ss±hh:mm.

order\_id

number

required

**Идентификатор платежа**
Этот идентификатор вы таже получаете в ответ на запрос создания платежа ([order_id](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#order_id)) или проведение автоплатежа ([order_id](https://docs.softline.com/ru-ru/payment/payment-api-recurring#order_id)).

order\_name

string

required

**Дополненный идентификатор платежа**
Формат идентификатора, в котором к нему может быть добавлен префикс.

status

string

required

**Статус платежа**
Узнайте [подробнее о статусах платежа](https://docs.softline.com/ru-ru/payment/payment-statuses).

Варианты значений:

- **not paid** - оплата не завершена
- **paid** - оплата успешно завершена
- **deleted** - платеж удален, в том числе, если был сделан полный возврат

external\_id

string

required

**Идентификатор платежа на вашей стороне**
Этот идентификатор вы передаете при создании платежа ([payment_id](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#payment_id)) или проведении автоплатежа ([payment_id](https://docs.softline.com/ru-ru/payment/payment-api-recurring#payment_id)).

create\_date

string

required

**Дата и время создания платежа**
Если webhook-оповещение отправляется по событию order.created, то дата и время в этом параметре будут совпадать со значением, которое передано в параметре event\_date.

Формат: YYYY-MM-DDThh:mm:ss±hh:mm.

pay\_date

string

**Дата и время успешного завершения оплаты**
Если webhook-оповещение отправляется по событию order.payment.succeeded, то дата и время в этом параметре будут совпадать со значением, которое передано в параметре event\_date.

- Формат: YYYY-MM-DDThh:mm:ss±hh:mm
- Если оплата не завершена, то параметр будет передан с пустым значением ("")

currency

string

required

**Код валюты платежа**

- Формат: ISO 4217 alpha-3, 3 символа
- Варианты значений см. в [справочнике](https://docs.softline.com/ru-ru/payment/references-currencies)

locale

string

required

**Код языка интерфейса платежной формы**
Варианты значений см. в [справочнике](https://docs.softline.com/ru-ru/payment/references-locales).

recurring\_indicator

boolean

required

**Признак родительского заказа с возможностью автооплаты через Payments API**
Варианты значений:

- **true** - заказ является родительским и для него может быть инициирован автоплатеж через Payments API. Узнайте больше о сценариях такой покупки:
  - [Автоплатежи](https://docs.softline.com/ru-ru/payment/auto-payments-use-case)
  - [Покупка через корзину с последующими автоплатежами](https://docs.softline.com/ru-ru/payment/auto-payments-with-checkout-use-case)
- **false** - заказ не является родительским.

order\_detail\_url

string

required

**Cсылка на страницу платежной формы**
При получении webhook-оповещения по платежу/заказу в тестовой среде - ссылка будет предназначена для тестовой среды (ссылка будет иметь суффикс .demoslweb.com).

customer

object

required

**Данные покупателя**

customer

/

country

string

required

**Код страны покупателя**

- Формат: ISO 3166-1 alpha-2
- Варианты значений см. в [справочнике](https://docs.softline.com/ru-ru/payment/references-countries)

customer

/

type

string

required

**Тип покупателя**

Варианты значения:

- **physical** - физическое лицо
- **juridical** - юридическое лицо

customer

/

email

string

required

**E-mail покупателя**
Это значение, которые вы передали при создании платежа в параметре [customer.email](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#customer-email).

customer

/

first\_name

string

required

**Имя покупателя**
Это значение, которые вы передали при создании платежа в параметре [customer.first_name](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#customer-first_name).

customer

/

last\_name

string

required

**Фамилия покупателя**Это значение, которые вы передали при создании платежа в параметре [customer.last_name](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#customer-last_name).

customer

/

phone

string

**Телефон покупателя**
Это значение, которые вы передали при создании платежа в параметре [customer.phone](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#customer-phone). Если не заполнено, то параметр будет передан с пустым значением ("").

customer

/

vat\_number

string

**Номер налогоплательщика покупателя**
Это значение, которые вы передали при создании платежа в параметре [customer.vat_number](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#vat_number). Если не заполнено, то параметр будет передан с пустым значением ("").

customer

/

company\_name

string

**Наименование компании**
Это значение, которые вы передали при создании платежа в параметре [customer.company_name](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_name). Если не заполнено, то параметр будет передан с пустым значением ("").

customer

/

company\_billing\_address

string

**Юридический адрес компании**
Это значение, которые вы передали при создании платежа в параметре [customer.company_billing_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_billing_address). Если не заполнено, то параметр будет передан с пустым значением ("").

customer

/

company\_delivery\_address

string

**Фактический адрес компании**
Это значение, которые вы передали при создании платежа в параметре [customer. company_delivery_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#
company_delivery_address). Если не заполнено, то параметр будет передан с пустым значением ("").

product

object

required

**Данные платежа**

Если оповещение отправляется по **родительскому заказу при покупке через корзину с последующими автоплатежами**, то в запросе будут заполнены соответствующие данные о продукте/корзине. См. [описание формата в документации Checkout](https://docs.softline.com/ru-ru/checkout/webhooks-request).

product

/

id

string

required

Не используется, будет заполнено техническим значением.

product

/

vendor\_code

string

Не используется, будет передано пустым (NULL).

product

/

sku

string

Не используется, будет передано пустым ("").

product

/

business\_segment

string

Не используется, будет передано пустым ("").

product

/

name

string

required

**Описание платежа**
Это описание вы передаете при создании платежа ([payment_description](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#payment_description)) или проведении автоплатежа ([payment_description](https://docs.softline.com/ru-ru/payment/payment-api-recurring#payment_description)).

product

/

price

string

required

**Сумма платежа без VAT**

Формат: Число с 2 десятичными знаками, разделитель - точка. Передается как строка.

product

/

quantity

number

required

Не используется, всегда передается "1".

product

/

discount\_percent

string

Не используется, параметр будет передан с пустым значением ("").

product

/

discount\_amount

string

Не используется, параметр будет передан с пустым значением ("").

product

/

vat\_percent

string

required

**Процент VAT**

product

/

vat\_amount

string

required

**Сумма VAT**

- Передается в валюте заказа
- Формат: Число с 2 десятичными знаками, разделитель - точка, передается как строка
- Если процент VAT равен нулю, то параметр будет передан с значением "0.00"

product

/

amount

string

required

**Полная сумма платежа**

- Передается в валюте заказа
- Включает VAT
- Формат: число с 2 десятичными знаками, разделитель - точка, передается как строка

product

/

margin

string

required

**Сумма вашего дохода**

- Передается в валюте заказа
- Формат: число с 2 десятичными знаками, разделитель - точка, передается как строка

payment

object

required

**Информация об оплате**

payment

/

payment\_method

string

required

**Код платежного метода**
Варианты значений см. в [справочнике](https://docs.softline.com/ru-ru/payment/references-payment-methods).

payment

/

payment\_system\_name

string

required

**Название платежного метода** (техническое значение)

payment

/

payment\_error\_code

string

required\*

**Код ошибки оплаты**

\* - Обязательный параметр, если webhook-оповещение отправляется по событию ошибки оплаты (order.payment.failed), в ином случае не передается.

payment

/

payment\_error\_description

string

required\*

**Описание ошибки оплаты**

\* - Обязательный параметр, если webhook-оповещение отправляется по событию ошибки оплаты (order.payment.failed), в ином случае не передается.

payment

/

card\_type

string

**Тип банковской карты покупателя**
Примеры значений: Visa, MASTERCARD.

Может быть заполнено, если покупатель успешно завершил оплату банковской картой. В ином случае, параметр будет передан с пустым значением ("").

payment

/

card\_last\_4

string

**Последние 4 цифры номера банковской карты покупателя**

Может быть заполнено, если покупатель успешно завершил оплату банковской картой. В ином случае, параметр будет передан с пустым значением (null).

payment

/

card\_expiration\_date

string

**Срок окончания действия банковской карты покупателя**
Может быть заполнено, если покупатель успешно завершил оплату банковской картой. В ином случае, параметр будет передан с пустым значением ("").

Формат значения: MM/YYYY, например, 12/2026.

payment

/

is\_card\_expired

boolean

required

Не используется, всегда будет передано **false**.

payment

/

is\_installment\_payment

boolean

required

Не используется, всегда будет передано **false**.

additional\_data

array [objects]

**Дополнительные параметры**
Эти параметры могут быть заполнены при создании платежа ([additional_data](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#additional_data)) или в процессе обработки. Обратите внимание, срок хранения дополнительных параметров в платеже [ограничен](https://docs.softline.com/ru-ru/payment/order-additional-params#limitations).

additional\_data / [object]

/

name

string

required\*

**Название дополнительного параметра**

\* - Обязательный параметр, если параметр additional\_data передан.

additional\_data / [object]

/

value

string

required\*

**Значение дополнительного параметра**

\* - Обязательный параметр, если параметр additional\_data передан.

return

object

**Информация о возврате**

Передается, если webhook-оповещение отправлено по событию **product.returned**. В ином случае не передается.

return

/

type

string

required\*

**Тип операции**

\* - Обязательный параметр, если был передан параметр return.

Варианты значений:

- **returned** - возврат/chargeback
- **removed** - не используется в Softline Payments

return

/

date

required\*

**Дата и время возврата**.
Если webhook-оповещение отправляется по событию product.returned, то дата и время в этом параметре будут совпадать со значением, которое передано в параметре event\_date.

- \* - Обязательный параметр, если был передан параметр return.
- Формат: YYYY-MM-DDThh:mm:ss±hh:mm.

return

/

reason

string

required\*

**Описание причины возврата**

\* - Обязательный параметр, если был передан параметр return.

Примеры значений:

- Географически ограничения
- Повторная оплата
- ChargeBack
- Дубли заказа
- Тестовый заказ

или другая причина.

document\_part

string

required

Не используется, всегда будет передано "1-of-1".

## Ответ на оповещение

В случае получения оповещения ваш веб-сервис должен вернуть ответ на полученное оповещение. Время ожидания ответа: **1 минута**.

Возможные ответы:

- **HTTP/1.1 200 OK** - оповещение успешно получено
- Любой другой ответ или отсутствие ответа - оповещение не получено

В случае, если оповещение не было получено, то:

- Отправка будет повторяться по следующему расписанию: **1 раз в 20 минут**
- Повторная отправка будет выполняться до тех пор, пока не будет получен код ответа **HTTP/1.1 200 OK** или не будет совершено **10 попыток**
- При повторной отправке данные уведомления не обновляются. В случае изменения заказа/платежа во время отправки оповещения - содержание оповещения не изменится
