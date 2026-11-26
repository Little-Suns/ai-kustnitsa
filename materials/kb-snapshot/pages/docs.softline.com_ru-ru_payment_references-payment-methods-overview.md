# Обзор платежных методов

- В тестовой среде доступны платежные методы по умолчанию
- В режиме продаж список платежных методов определяется согласно вашему договору

## Доступно по умолчанию

| **Платежный метод** | **Банковская карта** | **Банковский платеж** |
| :--- | :---: | :---: |
| **Код платежного метода**(для API и webkooks) | CreditCard | BankTransfer |
| **Категория** | Cards | BankTransfer |
| **Валюты** | RUB | RUB |
| **Тип покупателя** | По умолчанию только физические лица; оплата юридическими лицами доступна по запросу | Физические и юридические лица |
| **Страна покупателя** | Россия | Россия |
| **Тип оплаты** | Online | Offline |
| **Тип взаимодействия** | Не требует перехода на сайт платежного метода | В приложении банка или отделении банка |
| **Скорость зачисления платежей** | Мгновенно | 3-5 рабочих дней после оплаты |
| **Автооплаты** | **Да** | Нет |
| **Возвраты** | **Да** | **Да** |
| **Оспаривание платежей** (Chargebacks) | **Да** | Нет |
|  | [Подробнее](https://docs.softline.com/ru-ru/payment/references-payment-methods-card) | [Подробнее](https://docs.softline.com/ru-ru/payment/references-payment-methods-bank-transfer) |

## Дополнительные платежные методы

Дополнительные платежные методы подключаются в режиме продаж по запросу. Напишите нам (request@softline.com), чтобы узнать условия подключения.

| **Валюта** | **Код платежного метода** | **Поддержка автооплаты** | **Тип покупателя** | **Требования к передаче данных покупателя** ([customer](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#customer)) |
| --- | --- | --- | --- | --- |
| RUB | SBP | Нет | Физические лица | Не передавайте параметры: [company_name](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_name), [vat_number](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#vat_number), [company_billing_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_billing_address), [company_delivery_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#%20company_delivery_address), [kpp](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#kpp).<br><br>Прочие опциональные параметры не имеют дополнительных ограничений. |
| RUB | OnlineBanking | **Да** | Физические лица |  |
| RUB | Ewallet | Нет | Физические лица |  |
| RUB | SmsPayment | Нет | Физические лица |  |
