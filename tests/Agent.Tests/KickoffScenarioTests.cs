using System.Text;
using System.Text.Json;
using Agent.Tests.Infrastructure;
using Xunit.Abstractions;

namespace Agent.Tests;

// Kickoff scenario «не знаю, что нужно» on a scripted model and a fake catalog: checks the whole chain of turns
// (slots between turns, buttons, rules, quote attachment) and prints the transcript (dotnet test --logger "console;verbosity=detailed").
[Collection(PostgresCollection.Name)]
public sealed class KickoffScenarioTests(PostgresFixture postgres, ITestOutputHelper output) : IAsyncLifetime
{
    private readonly AgentHost _host = new(postgres);
    private readonly Guid _conversation = Guid.NewGuid();
    private readonly StringBuilder _transcript = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        output.WriteLine(_transcript.ToString());
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Unknown_product_three_questions_two_options_russian_analog_quote()
    {
        _host.CatalogTool("search_products", new
        {
            mode = "hybrid",
            results = new object[]
            {
                new { group_id = "100", name = "Kaspersky Endpoint Security для бизнеса Расширенный", vendor = "Kaspersky",
                    @short = "Защита рабочих станций, файловых и почтовых серверов", price_min = 4210, price_max = 9870,
                    available = true, in_ru_registry = true, url = "https://store.softline.ru/kaspersky/kes-advanced/" },
                new { group_id = "200", name = "Dr.Web Enterprise Security Suite", vendor = "Доктор Веб",
                    @short = "Комплексная защита сети: рабочие станции, файловые и почтовые серверы", price_min = 3150, price_max = 7900,
                    available = true, in_ru_registry = true, url = "https://store.softline.ru/drweb/esss/" },
            },
        });
        _host.CatalogTool("pick_offer", new
        {
            status = "match", key = "100", offer_id = 777001, name = "Kaspersky Endpoint Security для бизнеса Расширенный, 50-99 узлов, 1 год",
            price = 5120, price_per = "узел", qty = 50, total = 256000, url = "https://store.softline.ru/kaspersky/kes-advanced/",
        });
        _host.CatalogTool("create_quote", new
        {
            status = "created", quote_id = "6f1c", number = "КП-2026-0042", url = "/api/quotes/6f1c.pdf", total = 256000,
            vat = 0, valid_until = "2026-12-26",
        });

        _host.Model(
            Completions.Tool("update_slots", new { slots = new { task = "защита почты и файлов", users = "50" } }),
            Completions.Text("Здравствуйте! Подберу защиту под вашу задачу. Уточните, пожалуйста:\n" +
                             "1. Почта и файлы на своих серверах или в облаке? Какая ОС?\n" +
                             "2. Тип организации: коммерческая или государственная?\n" +
                             "3. Есть ли ориентир по бюджету?"));
        var t1 = await Turn("Не знаю, что нужно, но хотим защитить почту и файлы на 50 сотрудников");
        Assert.Contains("3.", Message(t1));
        Assert.DoesNotContain("4.", Message(t1));

        _host.Model(
            Completions.Tools([
                ("update_slots", new { slots = new { deployment = "свои серверы, Windows", org_type = "коммерческая", budget = "до 300 тыс" } }),
                ("search_products", new { query = "защита почтовых и файловых серверов и рабочих станций", filters = new { org_type = "коммерческая" } }),
            ]),
            Completions.Text("Подойдут два варианта:\n" +
                             "1. Kaspersky Endpoint Security для бизнеса Расширенный — защищает рабочие станции, файловые и почтовые " +
                             "серверы из одной консоли; от 4 210 до 9 870 ₽ за узел.\n" +
                             "2. Dr.Web Enterprise Security Suite — комплексная защита сети, включая почтовые и файловые серверы; " +
                             "от 3 150 до 7 900 ₽.\nКакой вариант рассмотрим подробнее?"));
        var t2 = await Turn("Свои серверы на Windows, коммерческая, бюджет до 300 тыс. руб.");
        Assert.Contains("4 210", Message(t2));

        _host.Model(
            Completions.Tool("search_products", new { query = "защита почтовых и файловых серверов", filters = new { is_russian = true } }),
            Completions.Text("Да, оба варианта российские и входят в реестр отечественного ПО: Kaspersky и Dr.Web."));
        await Turn("А есть российский аналог?");

        _host.Model(
            Completions.Tool("pick_offer", new { group_id = "100", slots = new { nodes = "50", term_months = "12", org_type = "коммерческая" } }),
            Completions.Text("Kaspersky Endpoint Security для бизнеса Расширенный на 50 узлов на 1 год: 5 120 ₽ за узел, " +
                             "итого 256 000 ₽. Подготовить КП?"));
        var t4 = await Turn("Берём Касперского на год");
        Assert.Contains("256 000 ₽", Message(t4));

        _host.Model(
            Completions.Tool("create_quote", new { items = new[] { new { offer_id = 777001, qty = 50 } }, customer_name = "ООО Ромашка", payment = "prepay" }),
            Completions.Text("Готово: КП № КП-2026-0042 на 256 000 ₽, PDF во вложении."));
        var t5 = await Turn("Да, сделайте КП на ООО Ромашка, предоплата");
        Assert.Contains(t5, e => e.GetProperty("type").GetString() == "message" && e.GetProperty("attachments").GetArrayLength() == 1);
    }

    private async Task<List<JsonElement>> Turn(string text)
    {
        _transcript.AppendLine($"Клиент: {text}");
        var events = await _host.TurnAsync(_conversation, text);
        foreach (var e in events)
        {
            switch (e.GetProperty("type").GetString())
            {
                case "status":
                    _transcript.AppendLine($"  [status] {e.GetProperty("text").GetString()}");
                    break;
                case "handoff":
                    _transcript.AppendLine($"  [handoff] {e.GetProperty("ticketId").GetString()}");
                    break;
                case "error":
                    _transcript.AppendLine($"  [error] {e.GetProperty("code").GetString()}");
                    break;
                case "message":
                    _transcript.AppendLine("Агент: " + e.GetProperty("text").GetString());
                    if (e.TryGetProperty("buttons", out var buttons))
                    {
                        _transcript.AppendLine("  [кнопки] " + string.Join(" | ", buttons.EnumerateArray().Select(b => b.GetProperty("label").GetString())));
                    }

                    if (e.TryGetProperty("form", out var form))
                    {
                        _transcript.AppendLine("  [форма] " + string.Join(" | ", form.GetProperty("fields").EnumerateArray()
                            .Select(f => f.GetProperty("label").GetString())));
                    }

                    if (e.TryGetProperty("attachments", out var files))
                    {
                        _transcript.AppendLine("  [вложение] " + string.Join(", ", files.EnumerateArray().Select(f =>
                            $"{f.GetProperty("name").GetString()} {f.GetProperty("url").GetString()}")));
                    }

                    break;
            }
        }

        _transcript.AppendLine();
        return events;
    }

    private static string Message(List<JsonElement> events) =>
        events.Single(e => e.GetProperty("type").GetString() == "message").GetProperty("text").GetString()!;
}
