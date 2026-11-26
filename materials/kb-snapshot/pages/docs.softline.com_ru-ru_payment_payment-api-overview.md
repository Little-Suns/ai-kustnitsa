# Payments API

## Обзор возможностей

API предназначено для выполнения действий, необходимых для проведения платежей. Узнайте [подробнее о возможных сценариях использования](https://docs.softline.com/ru-ru/payment/use-cases-overview) запросов.

Используйте API для выполнения действий:

- [**Создание платежа**](https://docs.softline.com/ru-ru/payment/payment-api-create-payment)
  ```code-block__wrap
  POST /v1/payment
  ```
  - Используется во всех сценариях
  - **Результат выполнения**:
    - Cоздан платеж в статусе **not paid**
    - Доступна платежная форма на стороне Softline Payments для проведения оплаты
- [**Проведение автоплатежа**](https://docs.softline.com/ru-ru/payment/payment-api-recurring)
  ```code-block__wrap
  POST /v1/payment/recurring
  ```
  - Используется в сценариях: Проведение автоплатежей [с оплатой](https://docs.softline.com/ru-ru/payment/auto-payments-use-case) при первой операции
  - **Результат выполнения:**
    - Создан платеж для проведения автооплаты
    - Инициирована его оплата с платежными данными из родительского платежа
