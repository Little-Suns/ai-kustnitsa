using System.Text.Json.Nodes;
using Agent.Dialog;

namespace Agent.Tests;

public sealed class PriceGuardTests
{
    [Theory]
    [InlineData("Цена — 12 990 ₽.", 12990)]
    [InlineData("Цена 12990 руб.", 12990)]
    [InlineData("итого 1 200,50 рублей", 1200.50)]
    [InlineData("всего 45 990 р.", 45990)]
    [InlineData("стоит 990₽", 990)]
    [InlineData("около 12 тыс. ₽", 12000)]
    [InlineData("12 990 ₽", 12990)]
    public void Finds_amounts_in_rubles(string text, double expected)
    {
        var mention = Assert.Single(PriceGuard.Find(text));
        Assert.Equal((decimal)expected, Assert.Single(mention.Values));
    }

    [Fact]
    public void Finds_both_ends_of_a_range()
    {
        var mention = Assert.Single(PriceGuard.Find("от 21 500 до 412 000 ₽"));
        Assert.Equal([21500m, 412000m], mention.Values);

        Assert.Equal([10000m, 20000m], Assert.Single(PriceGuard.Find("10–20 тыс. руб.")).Values);
    }

    [Theory]
    [InlineData("Лицензия на 50 пользователей на 12 месяцев")]
    [InlineData("Нужно 2 рабочих места и 3 сервера")]
    [InlineData("Версия 2024, скидка 10%")]
    public void Ignores_numbers_that_are_not_money(string text) => Assert.Empty(PriceGuard.Find(text));

    [Fact]
    public void Amount_not_in_tool_answers_is_unknown()
    {
        var allowed = new HashSet<decimal>(PriceGuard.PricesInToolOutput("""{"status":"match","price":45990.00,"total":91980,"qty":2}"""));

        Assert.Empty(PriceGuard.Unknown("Цена 45 990 ₽, за 2 шт. — 91 980 ₽.", allowed));
        var unknown = Assert.Single(PriceGuard.Unknown("Цена 45 990 ₽, со скидкой 39 990 ₽.", allowed));
        Assert.Equal(39990m, unknown.Values[0]);
    }

    [Fact]
    public void A_range_is_allowed_only_if_both_ends_are_known()
    {
        var allowed = new HashSet<decimal> { 21500m };

        Assert.Single(PriceGuard.Unknown("от 21 500 до 412 000 ₽", allowed));
    }

    [Fact]
    public void Numbers_inside_tool_strings_are_allowed_too()
    {
        var allowed = new HashSet<decimal>(PriceGuard.PricesInToolOutput(
            """[{"url":"https://store.softline.ru/delivery_info/","text":"Доставка по Москве — 1 000 ₽"}]"""));

        Assert.Empty(PriceGuard.Unknown("Доставка по Москве стоит 1 000 ₽.", allowed));
    }

    [Fact]
    public void Client_budget_in_thousands_is_allowed_when_repeated()
    {
        var allowed = new HashSet<decimal>(PriceGuard.NumbersIn("бюджет до 300 тыс. руб."));

        Assert.Empty(PriceGuard.Unknown("В бюджет 300 000 ₽ укладываются оба варианта.", allowed));
    }

    [Fact]
    public void Strip_replaces_only_the_unknown_amounts()
    {
        const string text = "Цена 45 990 ₽, со скидкой 39 990 ₽.";
        var unknown = PriceGuard.Unknown(text, new HashSet<decimal> { 45990m });

        Assert.Equal($"Цена 45 990 ₽, со скидкой {PriceGuard.StripReplacement}.", PriceGuard.Strip(text, unknown));
    }
}

public sealed class QuoteGuardTests
{
    private static DialogState StateWithMatch()
    {
        var state = new DialogState();
        state.Observe(ToolNames.PickOffer, new JsonObject { ["group_id"] = "16940" },
            """{"status":"match","key":"16940","offer_id":555,"name":"MDaemon","price":45990,"qty":2,"total":91980}""");
        return state;
    }

    [Fact]
    public void Offer_from_a_match_passes_with_its_qty_by_default()
    {
        var check = QuoteGuard.Check(JsonNode.Parse("""{"items":[{"offer_id":555}],"payment":"postpay","customer_name":"ООО Ромашка"}""")!.AsObject(),
            StateWithMatch());

        Assert.Null(check.Error);
        Assert.Equal(555, (long)check.Request!["items"]![0]!["offer_id"]!);
        Assert.Equal(2, (int)check.Request["items"]![0]!["qty"]!);
        Assert.Equal("postpay", (string?)check.Request["payment"]);
    }

    [Fact]
    public void Offer_not_from_a_match_is_rejected()
    {
        var check = QuoteGuard.Check(JsonNode.Parse("""{"items":[{"offer_id":555,"qty":1},{"offer_id":777,"qty":1}],"customer_name":"ООО Ромашка"}""")!.AsObject(),
            StateWithMatch());

        Assert.Null(check.Request);
        Assert.Contains("777", check.Error);
    }

    // T-533 review: a match without a price is never quotable; a priced match not in stock is, and keeps the flag.
    [Fact]
    public void Match_without_price_is_not_quotable_and_out_of_stock_match_keeps_its_flag()
    {
        var state = new DialogState();
        state.Observe(ToolNames.PickOffer, new JsonObject { ["group_id"] = "1" },
            """{"status":"match","key":"1","offer_id":555,"name":"X","price":0,"qty":1,"total":0}""");
        Assert.NotNull(QuoteGuard.Check(JsonNode.Parse("""{"items":[{"offer_id":555,"qty":1}],"customer_name":"ООО Ромашка"}""")!.AsObject(), state).Error);

        state.Observe(ToolNames.PickOffer, new JsonObject { ["group_id"] = "2" },
            """{"status":"match","key":"2","offer_id":556,"name":"Y","price":490,"qty":1,"total":490,"in_stock":false}""");
        Assert.Null(QuoteGuard.Check(JsonNode.Parse("""{"items":[{"offer_id":556,"qty":1}],"customer_name":"ООО Ромашка"}""")!.AsObject(), state).Error);
        Assert.False(Assert.Single(state.Offers).InStock);
    }

    [Fact]
    public void Need_or_unavailable_never_makes_an_offer_quotable()
    {
        var state = new DialogState();
        state.Observe(ToolNames.PickOffer, new JsonObject { ["group_id"] = "1" },
            """{"status":"unavailable","key":"1","offer_id":555,"name":"X","reason":"Нет цены в фиде"}""");

        var check = QuoteGuard.Check(JsonNode.Parse("""{"items":[{"offer_id":555,"qty":1}]}""")!.AsObject(), state);

        Assert.NotNull(check.Error);
    }

    [Fact]
    public void Customer_name_comes_from_slots_or_the_quote_is_rejected()
    {
        var state = StateWithMatch();
        var args = JsonNode.Parse("""{"items":[{"offer_id":555,"qty":1}]}""")!.AsObject();

        Assert.Contains("customer_name", QuoteGuard.Check(args, state).Error);

        state.MergeSlots(new JsonObject { ["customer_name"] = "ООО Ромашка" });
        Assert.Equal("ООО Ромашка", (string?)QuoteGuard.Check(args, state).Request!["customer_name"]);
    }

    // T-534: ИНН/КПП of the customer reach create_quote from the arguments or the dialog slots; empty ones are not sent.
    [Fact]
    public void Inn_and_kpp_come_from_args_or_slots()
    {
        var state = StateWithMatch();
        state.MergeSlots(new JsonObject { ["customer_name"] = "ООО Ромашка", ["inn"] = "7707083893", ["kpp"] = "773601001" });

        var fromSlots = QuoteGuard.Check(JsonNode.Parse("""{"items":[{"offer_id":555,"qty":1}]}""")!.AsObject(), state).Request!;
        Assert.Equal(("7707083893", "773601001"), ((string?)fromSlots["inn"], (string?)fromSlots["kpp"]));

        var fromArgs = QuoteGuard.Check(JsonNode.Parse("""{"items":[{"offer_id":555,"qty":1}],"inn":"500100732259","kpp":""}""")!.AsObject(),
            StateWithMatch()).Error;
        Assert.Contains("customer_name", fromArgs);

        state = StateWithMatch();
        state.MergeSlots(new JsonObject { ["customer_name"] = "ИП Иванов" });
        var request = QuoteGuard.Check(JsonNode.Parse("""{"items":[{"offer_id":555,"qty":1}],"inn":"500100732259","kpp":""}""")!.AsObject(), state).Request!;
        Assert.Equal("500100732259", (string?)request["inn"]);
        Assert.False(request.ContainsKey("kpp"));
    }

    [Fact]
    public void Empty_items_are_rejected() =>
        Assert.NotNull(QuoteGuard.Check(new JsonObject(), StateWithMatch()).Error);
}

public sealed class DialogStateTests
{
    [Fact]
    public void Slots_merge_and_survive_serialization()
    {
        var state = new DialogState();
        state.MergeSlots(JsonNode.Parse("""{"users":"50","need_ru":true,"task":"защита почты"}""")!.AsObject());
        state.MergeSlots(JsonNode.Parse("""{"task":"","budget":"до 100 тыс"}""")!.AsObject());

        var restored = DialogState.Parse(state.Serialize());

        Assert.Equal(new Dictionary<string, string> { ["users"] = "50", ["need_ru"] = "да", ["budget"] = "до 100 тыс" }, restored.Slots);
    }

    [Fact]
    public void Search_results_are_remembered_newest_first()
    {
        var state = new DialogState();
        state.Observe(ToolNames.SearchProducts, null,
            """{"mode":"hybrid","results":[{"group_id":"1","name":"A"},{"group_id":"2","name":"B","vendor":"V"}]}""");

        Assert.Equal(["1", "2"], state.Products.Select(p => p.GroupId));
        Assert.DoesNotContain(2m, state.AllowedAmounts()); // a group id is not a price (T-524)
    }

    [Fact]
    public void Need_is_kept_as_current_pick_and_gives_buttons()
    {
        var state = new DialogState();
        state.Observe(ToolNames.PickOffer, JsonNode.Parse("""{"group_id":"7","slots":{"users":"50"}}""")!.AsObject(),
            """{"status":"need","key":"7","need":[{"param":"term_months","label":"Срок, мес.","values":[12,24,36]}]}""");

        Assert.Equal("need", state.CurrentPick!.Status);
        Assert.Equal("50", state.CurrentPick.Slots["users"]);
        var buttons = ReplyButtons.FromNeed(state.CurrentPick.Need);
        Assert.Equal(["12 мес.", "24 мес.", "36 мес."], buttons.Select(b => b.Label));
        Assert.Equal("Срок 24 мес.", buttons[1].Value);
    }

    [Fact]
    public void Offer_id_options_become_buttons_by_name()
    {
        var need = JsonNode.Parse(
            """[{"param":"offer_id","label":"Вариант","values":[1,2],"options":[{"offer_id":1,"name":"Продление"},{"offer_id":2,"name":"Продление просроченной"}]}]""");

        Assert.Equal(["Продление", "Продление просроченной"], ReplyButtons.FromNeed(need).Select(b => b.Label));
    }

}

// T-544: forms under the assistant message.
public sealed class ReplyFormsTests
{
    // The form under the message is built from need only — the model cannot add a field or a value.
    [Fact]
    public void Need_form_has_exactly_the_params_and_values_of_need()
    {
        var need = JsonNode.Parse("""
            [{"param":"license_type","label":"Тип лицензии","values":["Полная версия","Продление","Продление"]},
             {"param":"users","label":"Число пользователей","values":[5,10,15,20,25,30,40,50,100]},
             {"param":"term_months","label":"Срок, мес.","values":[24,36]},
             {"param":"platform","label":"Платформа","values":[]}]
            """);

        var form = ReplyForms.FromNeed(need)!;

        Assert.Equal("offer_params", form.Id);
        Assert.Equal(["license_type", "users", "term_months"], form.Fields.Select(f => f.Id)); // no values — no field
        Assert.Equal(["Полная версия", "Продление"], form.Fields[0].Options!.Select(o => o.Value));
        Assert.Equal(["5", "10", "15", "20", "25", "30", "40", "50", "100"], form.Fields[1].Options!.Select(o => o.Value));
        Assert.Equal(["24 мес.", "36 мес."], form.Fields[2].Options!.Select(o => o.Label));
        Assert.Equal(["Тип лицензии", "Пользователей", "Срок"], form.Fields.Select(f => f.Label));
        Assert.All(form.Fields, f => Assert.Equal((FormField.Select, true), (f.Type, f.Required)));
    }

    [Fact]
    public void Offer_id_need_becomes_a_select_of_variant_names()
    {
        var need = JsonNode.Parse(
            """[{"param":"offer_id","label":"Вариант","values":[1,2],"options":[{"offer_id":1,"name":"Продление"},{"offer_id":2,"name":"Продление просроченной"}]}]""");

        var field = Assert.Single(ReplyForms.FromNeed(need)!.Fields);

        Assert.Equal("Вариант", field.Label);
        Assert.Equal([("1", "Продление"), ("2", "Продление просроченной")], field.Options!.Select(o => (o.Value, o.Label)));
        Assert.Null(ReplyForms.FromNeed(JsonNode.Parse("[]")));
        Assert.Null(ReplyForms.FromNeed(null));
    }

    [Fact]
    public void Requisites_form_is_a_whitelist_prefilled_from_slots()
    {
        var slots = new Dictionary<string, string> { ["customer_name"] = "ООО «Интеллект-Платформа»", ["kpp"] = "667801001", ["payment"] = "Постоплата" };

        var form = ReplyForms.Requisites(["kpp", "drop table", "payment", "customer_name", "inn"], slots);

        Assert.Equal("quote_requisites", form.Id);
        Assert.Equal(["customer_name", "inn", "kpp", "payment"], form.Fields.Select(f => f.Id));
        Assert.Equal(["ООО «Интеллект-Платформа»", null, "667801001", "postpay"], form.Fields.Select(f => f.Value));
        Assert.Equal(["Организация", "ИНН", "КПП", "Оплата"], form.Fields.Select(f => f.Label));
        Assert.Equal([true, true, false, true], form.Fields.Select(f => f.Required));
        Assert.Equal(["Предоплата", "Постоплата"], form.Fields[3].Options!.Select(o => o.Label));

        // Nothing valid asked — all fields; payment defaults to prepay.
        var all = ReplyForms.Requisites(["price"], new Dictionary<string, string>());
        Assert.Equal(ReplyForms.RequisiteFields, all.Fields.Select(f => f.Id));
        Assert.Equal("prepay", all.Fields[3].Value);
    }

    [Theory]
    [InlineData("7707083893", true)]
    [InlineData("500100732259", true)]
    [InlineData("77070838931", false)]
    [InlineData("770708389", false)]
    public void Inn_pattern_is_ten_or_twelve_digits(string inn, bool valid) =>
        Assert.Equal(valid, System.Text.RegularExpressions.Regex.IsMatch(inn, ReplyForms.InnPattern));

    [Fact]
    public void Only_a_missing_customer_asks_for_the_requisites_form()
    {
        var state = new DialogState();
        state.Observe(ToolNames.PickOffer, new JsonObject { ["group_id"] = "16940" },
            """{"status":"match","key":"16940","offer_id":555,"name":"MDaemon","price":45990,"qty":2,"total":91980}""");
        Assert.True(QuoteGuard.Check(JsonNode.Parse("""{"items":[{"offer_id":555,"qty":1}]}""")!.AsObject(), state).NeedsRequisites);
        Assert.False(QuoteGuard.Check(JsonNode.Parse("""{"items":[{"offer_id":999,"qty":1}]}""")!.AsObject(), state).NeedsRequisites);
    }
}
