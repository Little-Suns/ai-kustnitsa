# Добавление up-sell предложения для продукта с динамическими характеристиками

## Обзор возможностей

**Up-sell предложение** – это всплывающее предложение заменить один из продуктов в корзине, на другой. Оно открывается в модальном окне поверх страницы корзины и может содержать сразу несколько продуктов. Если покупатель выбирает один из них, то первоначальный продукт удаляется из корзины, а продукт из предложения добавляется в нее.

Предложение может быть показано покупателю в следующих ситуациях:

- **При входе в корзину** - в тот момент, когда покупатель переходит по ссылке на покупку и добавляет продукт в корзину
- **При выходе из корзины** - в тот момент, когда курсор мыши покупателя выходит за пределы активной области окна браузера с открытой корзиной
- **В обоих случаях**, при этом:
  - Содержание каждого предложения управляется отдельно
  - Предложение при выходе из корзины не будет показано, если перед этим покупатель уже заменил один из продуктов в корзине

Все продукты в up-sell предложении имеют динамические характеристиками, то есть их свойства вы передаете в запросе.

Используйте up-sell предложения, чтобы, например, предложить покупателю такой же продукт, как тот, который он выбрал сам, но с расширенными характеристиками (например, поддержка большего количества устройств), дополнительными опциями (техподдержка), изменением условий подписки (например, подписка с автоматическим продлением или подписка на другой срок).

## Как это работает

### Up-sell только при входе в корзину

1. Покупатель выбирает один или несколько продуктов на вашей стороне
2. Вы присылаете запрос на генерацию ссылки на покупку и передаете в нем:
   - Данные продуктов ([products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products)), выбранных покупателем, которые нужно добавить в корзину
   - Данные дополнительных продуктов ([upsell](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell)), которые нужно предложить в up-sell на замену для одного из продуктов в корзине

3. В ответ на запрос вы получаете **ссылку на покупку** и перенаправляете покупателя по ней в корзину на нашей стороне
   По этой ссылке можно совершить только одну покупку (аналогично, как и для всех продуктов с динамическими характеристиками)
4. Покупатель переходит по ссылке на покупку в **корзину**
5. Страница корзины открывается **с up-sell предложением в модальном окне**
   Up-sell предложение содержит данные продуктов из объекта [upsell](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell). В том числе для продуктов используются специальные названия ([upsell.products.name_for_upsell](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-name_for_upsell)), которые будут видны только в окне предложения.

[Пример работы (пожалуйста, не покупайте продукт из примера)](https://docs-demo.checkout.softline.ru.demoslweb.com/basket/flash/13772)

6. Если **покупатель выбирает продукт из предложения**, то:
   - Из корзины удаляется продукт, для которого было показано up-sell предложение
   - Вместо него в корзину добавляется продукт, выбранный покупателем в up-sell предложении. Обратите внимание, продукт добавляется с названием, переданным в параметре [upsell.products.name](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-name)
   - Модальное окно закрывается

В случае, если бы **покупатель закрыл up-sell предложение** (без выбора одного из продуктов в нем), то в корзине бы остался первоначальный продукт, данные которого были переданы в параметре [products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products). Покупатель не может повторно открыть up-sell предложение после того, как он было закрыто.

Обратите внимание, в примере в параметре [products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products) не был передан параметр с данными подписки ([products.subscription](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products-subscription)), поэтому у первоначального продукта в корзине нет подписки с автопродлением. Но у продуктов в up-sell предложении переданы данные подписки ([upsell.products.subscription](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-subscription)). Поэтому при замене первоначального продукта на продукт из up-sell предложения в корзине появляется блок подписки с автопродлением.

### Up-sell только при выходе из корзины

1. Покупатель выбирает один или несколько продуктов на вашей стороне
2. Вы присылаете запрос на генерацию ссылки на покупку и передаете в нем:
   - Данные продуктов ([products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products)), выбранных покупателем, которые нужно добавить в корзину
   - Данные дополнительных продуктов ([upsell_exit](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit)), которые нужно предложить в up-sell на замену для одного из продуктов в корзине
3. В ответ на запрос вы получаете **ссылку на покупку** и перенаправляете покупателя по ней в корзину на нашей стороне
   По этой ссылке можно совершить только одну покупку (аналогично, как и для всех продуктов с динамическими характеристиками)
4. Покупатель переходит по ссылке на покупку в **корзину** и видит в ней продукты, данные которых были преданы в параметре [products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products)
5. Если покупатель пытается покинуть страницу корзины и выводит курсор за пределы активной области окна браузера, то ему открывается **с up-sell предложение в модальном окне**. Оно содержит данные продуктов из объекта [upsell_exit](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit). В том числе для продуктов используются специальные названия (upsell.products.name\_for\_upsell), которые будут видны только в окне предложения

[Пример работы (пожалуйста, не покупайте продукт из примера)](https://docs-demo.checkout.softline.ru.demoslweb.com/basket/flash/13785)

### Два up-sell предложения (при входе и при выходе из корзины)

1. Покупатель выбирает один или несколько продуктов на вашей стороне
2. Вы присылаете запрос на генерацию ссылки на покупку и передаете в нем:
   - Данные продуктов ([products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products)), выбранных покупателем, которые нужно добавить в корзину
   - Данные дополнительных продуктов ([upsell](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell)), которые нужно предложить в up-sell на замену для одного из продуктов в корзине
   - Данные дополнительных продуктов ([upsell_exit](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit)), которые нужно предложить в up-sell на замену для одного из продуктов в корзине
3. В ответ на запрос вы получаете **ссылку на покупку** и перенаправляете покупателя по ней в корзину на нашей стороне
   По этой ссылке можно совершить только одну покупку (аналогично, как и для всех продуктов с динамическими характеристиками)
4. Покупатель переходит по ссылке на покупку в **корзину**
5. Страница корзины открывается **с up-sell предложением в модальном окне**
   Up-sell предложение содержит данные продуктов из объекта [upsell](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell). В том числе для продуктов используются специальные названия ([upsell.products.name_for_upsell](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-name_for_upsell)), которые будут видны только в окне предложения.
6. Покупатель закрывает предложение, не выбирая ни один из продуктов из него (это условие должно быть выполнено, чтобы при выходе из корзины отобразилось второе up-sell предложение)
7. Если покупатель пытается покинуть страницу корзины и выводит курсор за пределы активной области окна браузера, то ему открывается **с up-sell предложение в модальном окне**. Оно содержит данные продуктов из объекта [upsell_exit](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit). В том числе для продуктов используются специальные названия (upsell.products.name\_for\_upsell), которые будут видны только в окне предложения

[Пример работы (пожалуйста, не покупайте продукт из примера)](https://docs-demo.checkout.softline.ru.demoslweb.com/basket/flash/13787)

## Вид up-sell предложения

*Описание дано на примере предложения, которое открывается при входе в корзину. Если вы хотите настроить предложение, которое открывается при выходе из корзины, то используйте такие же параметры, но внутри объекта [upsell_exit](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit).*

Up-sell предложение открывается в модальном окне, которое содержит следующие элементы:

- **Название окна с предложением** – является частью шаблона и не управляется через API
- **Заголовок предложения** – передается вами в запросе ([upsell.name](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-name))
  Например, это может быть название продукта, для которого вы предлагаете замену, или любой другой текст на ваше усмотрение
- **Описание предложения** – передается вами в запросе ([upsell.description](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-description))
  Необязательный текст, который будет показан под заголовком
- **Продукты на замену** – передаются вами в запросе ([upsell.products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products)). Вы можете передать от 1 до 3 продуктов.
  Каждый продукт содержит элементы:
  - **Название продукта на замену –** передается вами в запросе ([upsell.products.name_for_upsell](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-name_for_upsell))
    Может отличаться от того названия, которое покупатель увидит в корзине, после того как согласится на предложение. Используйте эту возможность, например, чтобы показать краткие названия для продуктов в предложении
  - **Итоговая цена** – рассчитывается на основании данных, которые вы передаете в запросе: цена за единицу ([upsell.products.price](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-price)), количество продукта ([upsell.products.quantity](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-quantity)). На цену также влияет начисление VAT, которое производится согласно вашему договору и с учетом параметра [upsell.products.vat_included](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#vat_included), переданного вами в запросе
  - **Сумма выгоды от покупки** – передается вами в запросе ([upsell.products.benefit](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-benefit))
    Это необязательное информационное значение, которое никак не влияет на расчет конечной цены и используется только для отображения в предложении. Рядом с суммой будет отображен дополнительный текст («Выгода» или «Экономия»), который является частью шаблона и не управляется через API
- **Кнопка подтверждения замены** - является частью шаблона и не управляется через API. Если покупатель нажимает на кнопку, то тот продукт, который выбран в окне предложения с помощью радиокнопки, добавляется в корзину. Продукт, для которого был предложен up-sell, удаляется из корзины
- **Иконка для отказа от предложения –** является частью шаблона и не управляется через API. Если покупатель нажимает на нее, то модальное окно закрывается и замены продукта в корзине не происходит. В корзине остаются продукты, которые выбрал покупатель
- **Изображение** – передается вам в запросе ([upsell.picture_url](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-picture_url))
  Это необязательный элемент, который доступен только при использовании индивидуального шаблона дизайна. Если вы хотите использовать индивидуальный шаблон предложения, отправьте запрос на email request@softline.com с описанием изменений шаблона по умолчанию.
  В качестве изображения вы можете использовать, например, изображение заменяемого продукта, баннер рекламной акции или любое другое изображение на ваше усмотрение. Если изображение не передано или было не доступно по URL, то оно не будет показано в окне предложения. Шаблон предложения работает таким образом, что покупатель не увидит сообщения об ошибке / пустого места под изображение или замещающее изображение. Изображение будет отмасштабировано, если его размер отличается от места, предусмотренного шаблоном

## Особенности использования базовых продуктов

**Базовый продукт** – это продукт на нашей стороне, из которого будут взяты значения свойств по умолчанию, для тех характеристик продукта, которые не передаются вами в запросе.

Для добавления в корзину нескольких продуктов, должны использоваться разные базовые продукты. Для продуктов на замену, которые предлагаются в up-sell, можно использовать один и тот же базовый продукт (или разные, если нужно чтобы из свойства по умолчанию отличались).

В запросе используются следующие параметры для передачи идентификаторов базовых продуктов:

- Продукты для добавления в корзину (products)
- Продукт в корзине с up-sell предложением (upsell.product\_id / upsell\_exit.product\_id)
- Продукты для отображения в up-sell (upsell.products / upsell\_exit.products)

### Продукты для добавления в корзину (products)

В параметре [products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products) передается список продуктов, которые нужно добавить в корзину. Это те продукты, которые выбрал покупатель.

- Для каждого продукта в массиве должен быть передан идентификатор базового продукта в параметре [products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products-id). Из этого базового продукта будут взяты значения свойств по умолчанию
- Если в корзину нужно добавить несколько продуктов, то для них нужно использовать разные базовые продукты (стандартная логика)

##

```plaintext
...
"products": [
  {
    "id": "11111",
    ...
  },
  {
    "id": "22222",
    ...
  }
...
```

### Продукт в корзине с up-sell предложением (upsell.product\_id / upsell\_exit.product\_id)

В параметрах [upsell.product_id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-product_id) / [upsell_exit.product_id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit-product_id) передается идентификатор продукта в корзине, для которого нужно показать up-sell предложение. Если покупатель выберет один из продуктов в up-sell предложении, то первоначальный продукт будет удален из корзины, и вместо него в корзину добавится выбранный продукт.

- Это должен быть один из тех продуктов, которые нужно добавить в корзину ([products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products)). Т.е. идентификатор в [upsell.product_id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-product_id) / [upsell_exit.product_id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit-product_id) должен быть равен одному из идентификаторов в [products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products-id)
- Идентификаторы в [upsell.product_id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-product_id) и [upsell_exit.product_id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit-product_id) могут отличаться между собой

##

```plaintext
...
"upsell": {
  "product_id": 11111,
  ...
  },
"upsell_exit": {
  "product_id": 11111,
  ...
  }
...
```

### Продукты для отображения в up-sell (upsell.products / upsell\_exit.products)

В параметре [upsell.products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products) / [upsell_exit.products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit-products) передается список продуктов, которые нужно показать в up-sell предложении. Если покупатель выберет один из них, то он будет добавлен в корзину. Динамические данные для добавления этих продуктов в корзину также передаются внутри массива [upsell.products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products) / [upsell_exit.products](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit-products).

- Для каждого продукта в массиве должен быть передан идентификатор базового продукта в параметре [upsell.products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-id) / [upsell_exit.products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit-products-id). Из этого базового продукта будут взяты значения свойств по умолчанию
- Идентификатор [upsell.products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-id) / [upsell_exit.products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit-products-id) должен отвечать условиям:
  - Может совпадать с идентификатором продукта в корзине ([products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products-id)), для которого отображается up-sell предложение ([upsell.product_id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-product_id) / [upsell_exit.product_id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit-product_id)), но не должен совпадать с любым другим идентификатором продукта в корзине
- Идентификаторы [upsell.products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-id) и [upsell_exit.products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit-products-id) могут отличаться между собой

##

```plaintext
...
"upsell": {
  ...
  "products": [
    {
      "id": 111111,
      ...
      },
    {
      "id": 111111,
      ...
      }
    ]
  },
"upsell_exit": {
  ...
  "products": [
    {
      "id": 111111,
      ...
      },
    {
      "id": 111111,
      ...
      }
    ]
  }
...
```

### Примеры данных

*Описание дано на примере предложения, которое открывается при входе в корзину. Если вы хотите настроить предложение, которое открывается при выходе из корзины, то используйте такие же параметры, но внутри объекта [upsell_exit](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell_exit).*

#### Один продукт в корзине + Up-sell

| **Параметры в запросе** | **Результат** |
| --- | --- |
| products.id = 11111<br><br>upsell.product\_id = 11111<br><br>upsell.products.id = 11111,11111 | **Допустимо**<br><br>Во всех случаях используется один базовый продукт, для которого могут быть переданы разные названия и цены в динамических характеристиках. Или, например, разные условия продления. |
| products.id = 11111<br><br>upsell.product\_id = **22222**<br><br>upsell.products.id = 11111,11111 | **Ошибка**<br><br>В качестве продукта, для которого нужно показать up-sell предложение ([upsell.product_id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-product_id)), передан продукт 22222, но его нет среди продуктов, которые нужно добавить в корзину ([products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products-id)) |
| products.id = 11111<br><br>upsell.product\_id = 11111<br><br>upsell.products.id = 22222,11111 | **Допустимо** |
| products.id = 11111<br><br>upsell.product\_id = 11111<br><br>upsell.products.id = 22222,33333 | **Допустимо** |

#### Несколько продуктов в корзине + Up-sell

| **Параметры в запросе** | **Результат** |
| --- | --- |
| products.id = 11111, 22222<br><br>upsell.product\_id = 11111<br><br>upsell.products.id = 11111,11111 | **Допустимо** |
| products.id = 11111, 11111<br><br>upsell.product\_id = **11111**<br><br>upsell.products.id = 11111,11111 | **Ошибка**<br><br>В списке продуктов корзины ([products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products-id)) передано два одинаковых базовых продукта (нарушена стандартная логика добавления нескольких продуктов в корзину, не связанная с up-sell предложениями) |
| products.id = 11111, 22222<br><br>upsell.product\_id = **33333**<br><br>upsell.products.id = 11111,11111 | **Ошибка**<br><br>В качестве продукта, для которого нужно показать up-sell предложение ([upsell.product_id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-product_id)), передан продукт 22222, но его нет среди продуктов, которые нужно добавить в корзину ([products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products-id)) |
| products.id = 11111, 22222<br><br>upsell.product\_id = 11111<br><br>upsell.products.id = 33333,44444 | **Допустимо** |
| products.id = 11111, 22222<br><br>upsell.product\_id = 11111<br><br>upsell.products.id = **22222**,44444 | **Ошибка**<br><br>В списке продуктов на замену ([upsell.products.id](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-products-id)) передан продукт 22222, который одновременно:<br><br><ul><li>находится среди продуктов корзины (<a href="https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products-id">products.id</a>)</li><li>не является продуктом, для которого нужно показать up-sell предложение (<a href="https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell-product_id">upsell.product_id</a>)</li></ul> |

## Особенности использования дополнительных параметров (additional\_data)

Дополнительные параметры - это служебные информационные данные, которые не отображаются покупателю и не влияют на оформление заказа.

Дополнительные параметры могут быть переданы:

- На уровне продукта ([products.additional_data](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products-additional_data)) - сохраняются на уровне позиции заказа.
- На уровне корзины ([additional_data](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#additional_data)) - сохраняются на уровне заказа и могут быть [использованы в дальнейшем](https://docs.softline.com/ru-ru/checkout/order-additional-params).
- На уровне продукта up-sell предложения ([upsell.products.additional_data](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#upsell.products.additional_data)):
  - Если какое-либо название параметра совпадает с названием из [products.additional_data](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products-additional_data) и/или [additional_data](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#additional_data), то на уровне продукта и заказа будут сохранены значения из up-sell предложения.
  - Если название не совпало, то значение будет добавлено к имеющимся (на уровне продукта и заказа).

### Пример запроса с дополнительными параметрами и up-sell предложением

```
{
  "currency": "RUB",
  "products": [
    {
      "id": 111111,
      "sku": "001",
      "name": "Демо продукт",
      "price": "300.00",
      "quantity": 1,
      "additional_data": {
        "SKU": "001",
        "referer7": "Демо продукт",
        "referer8": "Базовая версия"
      }
    }
  ],
  "additional_data": {
    "order": "Заказ через API",
    "referer7": "Заказ на демо продукт",
    "referer8": "Заказ на базовую версию"
  },
  "upsell": {
    "product_id": 111111,
    "name": "Специальное предложение",
    "products": [
      {
        "id": 111111,
        "sku": "002",
        "name": "Демо продукт с расширенной технической поддержкой",
        "name_for_upsell": "Демо продукт с расширенной технической поддержкой",
        "price": "350.00",
        "benefit": "50.00",
        "quantity": 1,
        "additional_data": {
          "SKU": "002",
          "referer7": "Демо продукт из апсейла",
          "referer8": "Версия с техподдержкой",
          "upsell": "апсейл 1"
        }
      }
    ]
  }
}
```

В этом запросе передаются данные, чтобы:

- Добавить в корзину **Демо продукт**
- Показать покупателю up-sell предложение с одним продуктом на замену **Демо продукт с расширенной технической поддержкой**

Если покупатель **не согласится** на замену продукта в корзине и оформит заказ, то:

- В заказ будут сохранены дополнительные параметры из [additional_data](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#additional_data):
  - **order** = Заказ через API
  - **referer7** = Заказ на демо продукт
  - **referer8** = Заказ на базовую версию
- В позицию заказа будут сохранены параметры из [products.additional_data](https://docs.softline.com/ru-ru/checkout/generate-checkout-link-api-request#products-additional_data):
  - **SKU** = 001
  - **referer7** = Демо продукт
  - **referer8** = Базовая версия

Если покупатель соглашается на замену и выбирает продукт **Демо продукт с расширенной технической поддержкой**, то:

- В заказ будут сохранены дополнительные параметры:
  - **order** = Заказ через API
  - **referer7** = Демо продукт из апсейла
  - **referer8** = Версия с техподдержкой
  - **SKU** = 002
  - **upsell** = апсейл 1
- В позицию заказа будут сохранены параметры:
  - **SKU** = 002
  - **referer7** = Демо продукт из апсейла
  - **referer8** = Версия с техподдержкой
  - **upsell** = апсейл 1
