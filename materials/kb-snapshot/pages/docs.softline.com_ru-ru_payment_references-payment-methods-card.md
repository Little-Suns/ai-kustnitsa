# Оплата банковской картой

## Обзор возможностей

При использовании этого метода оплаты покупатель может совершить платеж с помощью международных (например, **Visa, Mastercard**) и локальных банковских карт.

Возможность оплаты через данный платежный метод определятеся при вашем подключении к Softline Payments.

## Характеристики

| **Основные свойства** |  |
| --- | --- |
| Валюты платежей | **RUB** |
| Страна покупателя | Россия |
| Тип оплаты | Online |
| Тип взаимодействия | Не требует перехода на сайт платежного метода |
| Скорость обработки платежей | Мгновенно |
| Код платежного метода в API | **CreditCard** |
| **Поддержка дополнительных операций** |  |
| 3DS | По согласованию проверка 3DS при оплате может быть отключена. Данная опция является рекомендательной, и даже если 3DS отключено, в некоторых случаях проверка может быть запрошена по инициативе банка. |
| [Повторные автоматические платежи](https://docs.softline.com/ru-ru/payment/use-cases-overview) | Да |
| [Возвраты](https://docs.softline.com/ru-ru/payment/refund) | Да |
| Оспаривание платежей<br>(Chargebacks) | Да |
| **Ограничения** |  |
| Сумма платежа (min/max) | В тестовой среде без ограничений, в боевой среде согласно вашим условиям подключения |
| Принимаются карты | МИР, Visa, Mastercard, Maestro |
| Тип покупателя | По умолчанию только физические лица.<br>Оплата картами для юридических лиц подключаются по запросу. Напишите нам (request@softline.com), чтобы узнать условия подключения |

## Требования к передаче данных

При отправке запроса на создание платежа необходимо правильно заполнять поля с данными покупателя ([customer](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#customer)):

- **Обязательные параметры** (email, имя, фамилия) должны быть переданы в запросе.
  Вы можете передавать фейковые данные в этих параметрах, но такой платеж может быть отклонен эквайером из-за подозрения во фроде.
- При оплате физическим лицом:
  - Не передавайте параметры: [company_name](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_name), [vat_number](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#vat_number), [company_billing_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_billing_address), [company_delivery_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#%20company_delivery_address), [kpp](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#kpp).
- При оплате юридическим лицом:
  - Параметр [company_name](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_name) обязательный для заполнения.
  - Параметры [vat_number](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#vat_number), [company_billing_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_billing_address), [company_delivery_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#%20company_delivery_address), [kpp](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#kpp) являются рекомендуемыми, но необязательными. Если вы не заполняете какой-либо параметр, то не передавайте его в запросе полностью (передавать параметр с пустым значением неверно).
- Прочие опциональные поля не имеют дополнительных ограничений.

## Процесс оплаты

- Покупатель через платежную форму заполняет данные карты и нажимает кнопку оплаты.
- В процессе обработки в платежной форме отображается лоадер.
- В случае, если оплата завершена успешно, то покупатель автоматически перенаправляется на URL возврата ([return_success_url](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#return_success_url)).
- В ином случае в платежной форме отображается ошибка, покупатель может совершить повторную попытку оплаты.

## Дополнительно

[Тестовые платежные средства (карты и т.п.)](https://docs.softline.com/ru-ru/payment/references-payment-resources)
