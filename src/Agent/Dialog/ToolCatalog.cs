using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Agent.Dialog;

public static class ToolNames
{
    public const string SearchProducts = "search_products";
    public const string GetProduct = "get_product";
    public const string PickOffer = "pick_offer";
    public const string SearchKb = "search_kb";
    public const string CreateQuote = "create_quote";
    public const string Handoff = "handoff";
    public const string UpdateSlots = "update_slots";
    public const string RequestDetails = "request_details";
}

/// <summary>
/// Tools as declarations only (<see cref="AIFunctionDeclaration"/>): FunctionInvokingChatClient passes their calls back,
/// and <see cref="TurnRunner"/> runs them itself — to stream statuses, enforce hard rules and limits and log every call.
/// </summary>
public static class ToolCatalog
{
    public static readonly IReadOnlyList<AITool> All =
    [
        Declare(ToolNames.SearchProducts,
            "Поиск товаров в каталоге Store. Возвращает до 5 карточек: group_id, название, вендор, кратко, диапазон цен " +
            "(price_min/price_max = null — цены нет), меняющиеся параметры, ссылку. Запрос — название продукта или задача " +
            "своими словами («антивирус для 50 ПК», «защита почты»).",
            """
            {"type":"object","properties":{
              "query":{"type":"string","description":"Что ищем: название продукта или задача"},
              "filters":{"type":"object","properties":{
                "vendor":{"type":"string","description":"Вендор, например Kaspersky"},
                "is_russian":{"type":"boolean","description":"Только российские продукты"},
                "in_ru_registry":{"type":"boolean","description":"Только из реестра отечественного ПО (нужно госзаказчикам)"},
                "org_type":{"type":"string","description":"Тип организации: коммерческая, государственная, академическая, некоммерческая"},
                "product_type":{"type":"string","enum":["софт","электроника"]},
                "only_available":{"type":"boolean","description":"Только с ценой (наличие на складе показывает pick_offer: in_stock)"}
              }},
              "limit":{"type":"integer","minimum":1,"maximum":5}
            },"required":["query"]}
            """),
        Declare(ToolNames.GetProduct,
            "Карточка товара по group_id из search_products: описание, параметры, какие варианты есть (матрица), реестр, " +
            "есть ли цена (available — можно купить по цене, не «есть на складе»), диапазон цен. Для ответов на вопросы о продукте и чтобы понять, что уточнять.",
            """
            {"type":"object","properties":{"group_id":{"type":"string"}},"required":["group_id"]}
            """),
        Declare(ToolNames.PickOffer,
            "Сверка версий: по group_id и известным параметрам клиента выбирает ОДНУ позицию с ценой. Ответ status: " +
            "match — позиция (offer_id, name, price, qty, total, url; in_stock=false — нет на складе: цена действует, КП можно, " +
            "наличие и срок поставки подтвердит менеджер); need — каких параметров не хватает (need[].param, label, " +
            "values — допустимые значения, задайте по ним вопрос); unavailable — цены нет (цену уточнит менеджер); " +
            "not_found — такого сочетания нет (allowed — что есть). adjusted — что подогнано (например, ступень лицензий сверху). " +
            "Ключи slots: license_type, org_type, users, nodes, term_months, platform, offer_id. «любой» — параметр не важен.",
            """
            {"type":"object","properties":{
              "group_id":{"type":"string"},
              "slots":{"type":"object","description":"Например {\"users\":\"50\",\"term_months\":\"12\",\"license_type\":\"новая\"}",
                "additionalProperties":{"type":"string"}},
              "qty":{"type":"integer","minimum":1,"description":"Количество штук позиции (не число пользователей)"}
            },"required":["group_id"]}
            """),
        Declare(ToolNames.SearchKb,
            "Поиск в базе знаний Softline (доставка, оплата, документы, активация, условия). Возвращает фрагменты с адресом страницы.",
            """
            {"type":"object","properties":{"query":{"type":"string"},"limit":{"type":"integer","minimum":1,"maximum":5}},"required":["query"]}
            """),
        Declare(ToolNames.CreateQuote,
            "Коммерческое предложение (PDF), окончательное, уходит клиенту сразу. Только после явного согласия клиента и только из offer_id, полученных " +
            "в pick_offer со status=match. Возвращает номер, ссылку на PDF, сумму, НДС, срок действия.",
            """
            {"type":"object","properties":{
              "items":{"type":"array","items":{"type":"object","properties":{
                "offer_id":{"type":"integer"},"qty":{"type":"integer","minimum":1}},"required":["offer_id","qty"]}},
              "customer_name":{"type":"string","description":"Организация клиента, если назвал"},
              "inn":{"type":"string","description":"ИНН заказчика: 10 цифр у организации, 12 у ИП и физлица"},
              "kpp":{"type":"string","description":"КПП заказчика (только у организации), 9 символов"},
              "payment":{"type":"string","enum":["prepay","postpay"]}
            },"required":["items"]}
            """),
        Declare(ToolNames.Handoff,
            "Передать диалог менеджеру. Причины: no_price — нет цены (позиция с ценой, но не в наличии, продаётся без передачи); public_procurement — госзакупка, " +
            "тендер, 44-ФЗ/223-ФЗ; special_terms — особые условия (отсрочка, скидка, нестандартный договор, большой объём); " +
            "complaint — жалоба (проблема после покупки — сначала инструкция из search_kb); human_requested — клиент просит человека; not_found — нет в каталоге и базе знаний; " +
            "other — прочее (документы по старым заказам и т. п.). После передачи диалог ведёт менеджер.",
            """
            {"type":"object","properties":{
              "reason":{"type":"string","enum":["no_price","public_procurement","special_terms","complaint","human_requested","not_found","other"]},
              "summary":{"type":"string","description":"Кратко для менеджера: что нужно клиенту, что уже подобрано"},
              "slots":{"type":"object","description":"Что известно о потребности (как в update_slots), если ещё не записано","additionalProperties":{"type":"string"}}
            },"required":["reason","summary"]}
            """),
        Declare(ToolNames.UpdateSlots,
            "Записать, что известно о потребности клиента (сохраняется между ходами). Вызывайте, как только клиент сообщил " +
            "новое: продукт или задачу, число пользователей, срок, развёртывание, тип организации, бюджет, нужен ли российский продукт. " +
            "Пустая строка удаляет слот.",
            """
            {"type":"object","properties":{"slots":{"type":"object","properties":{
              "product":{"type":"string","description":"Продукт, если клиент его назвал"},
              "task":{"type":"string","description":"Задача клиента своими словами"},
              "users":{"type":"string","description":"Число пользователей/устройств"},
              "term":{"type":"string","description":"Срок лицензии"},
              "deployment":{"type":"string","description":"Облако / свой сервер / рабочие станции"},
              "org_type":{"type":"string","description":"коммерческая / государственная / академическая / некоммерческая"},
              "budget":{"type":"string"},
              "need_ru":{"type":"string","description":"да / нет / не важно"},
              "license_type":{"type":"string","description":"новая / продление"},
              "customer_name":{"type":"string","description":"Организация для КП"},
              "inn":{"type":"string","description":"ИНН для КП"},
              "kpp":{"type":"string","description":"КПП для КП (у организации)"}
            },"additionalProperties":{"type":"string"}}},"required":["slots"]}
            """),
        Declare(ToolNames.RequestDetails,
            "Показать клиенту под твоим сообщением форму реквизитов для КП: поля организации, ИНН, КПП и формы оплаты " +
            "(уже известное из slots подставится само). Вызывай, когда клиент согласился на КП, а в slots нет customer_name, " +
            "inn или kpp. Клиент заполнит форму или ответит текстом — потом запиши реквизиты в update_slots и вызови create_quote.",
            """
            {"type":"object","properties":{
              "fields":{"type":"array","description":"Какие поля спросить; по умолчанию все",
                "items":{"type":"string","enum":["customer_name","inn","kpp","payment"]}}
            }}
            """),
    ];

    private static AIFunctionDeclaration Declare(string name, string description, string schema) =>
        AIFunctionFactory.CreateDeclaration(name, description, JsonDocument.Parse(schema).RootElement.Clone());
}
