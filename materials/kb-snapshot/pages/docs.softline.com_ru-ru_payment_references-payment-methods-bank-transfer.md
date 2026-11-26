# Оплата с помощью банковского платежа

## Обзор возможностей

При использовании этого метода оплаты покупатель может совершить оплату с помощью банковского платежа.

Возможность оплаты через данный платежный метод определятеся при вашем подключении к Softline Payments.

## Характеристики

| **Основные свойства** |  |
| --- | --- |
| Валюты платежей | RUB |
| Страна покупателя | Россия |
| Тип оплаты | Offline |
| Тип взаимодействия | Оплата в приложении банка или отделении банка |
| Скорость обработки платежей | 3-5 рабочих дней после оплаты |
| Код платежного метода в API | **BankTransfer** |
| **Поддержка дополнительных операций** |  |
| [Повторные автоматические платежи](https://docs.softline.com/ru-ru/payment/use-cases-overview) | Нет |
| [Возвраты](https://docs.softline.com/ru-ru/payment/refund) | Да |
| Оспаривание платежей<br>(Chargebacks) | Нет |
| **Ограничения** |  |
| Сумма платежа (min/max) | В тестовой среде без ограничений, в боевой среде согласно вашим условиям подключения |
| Тип покупателя | Физические и юридические лица |

## Требования к передаче данных

При отправке запроса на создание платежа необходимо правильно заполнять поля с данными покупателя ([customer](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#customer)):

- **Обязательные параметры** (email, имя, фамилия) должны быть переданы в запросе.
  - При оплате физическим лицом имя и фамилия будут использованы для подстановки в платежный документ.
  - При оплате юридическим лицом вы можете передавать фейковые данные в этих параметрах, но такой платеж может быть отклонен эквайером из-за подозрения во фроде.
- При оплате физическим лицом:
  - Не передавайте параметры: [company_name](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_name), [vat_number](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#vat_number), [company_billing_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_billing_address), [company_delivery_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#%20company_delivery_address), [kpp](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#kpp).
- При оплате юридическим лицом:
  - Параметры [company_name](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_name), [vat_number](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#vat_number), [company_billing_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#company_billing_address), [company_delivery_address](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#%20company_delivery_address), [kpp](https://docs.softline.com/ru-ru/payment/payment-api-create-payment#kpp) являются обязательными. Их значения подставляются в платежный документ предназначенный для оплаты покупателем заказа.
- Прочие опциональные поля не имеют дополнительных ограничений..

## Процесс оплаты

- Покупателю в платежной форме отображается ссылка на платежный документ (квитация для физ.лиц/счет для юр.лиц) и инструкция о том, как совершить оплату.
- Покупатель совершает оплату в приложении банка или отделении банка.
