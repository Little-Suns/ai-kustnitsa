using Catalog.Quotes;
using UglyToad.PdfPig;

namespace Catalog.Tests;

public sealed class QuoteDocumentTests
{
    // Text of every page with whitespace collapsed (PdfPig splits words by its own heuristics).
    public static string PdfText(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var text = string.Join(" ", document.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
        return text.Replace(' ', ' ');
    }

    public static int PdfPages(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return document.NumberOfPages;
    }

    private static string Squash(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

    [Fact]
    public void Pdf_has_every_field_of_the_template_and_no_draft_mark()
    {
        var totals = QuoteCalculator.Calculate(
        [
            (new QuoteOffer(19579, "MDaemon Messaging Server (лицензия на 1 год), 50 пользователей", 120500m, false), 1),
            (new QuoteOffer(31337, "Astra Linux Special Edition, лицензия на 1 год", 15000m, true), 2),
        ], 22m, true);
        var options = new QuoteOptions();
        var model = new QuoteDocumentModel("КП-20261126-0007", new DateOnly(2026, 11, 26), new DateOnly(2026, 12, 6),
            "ООО «Ромашка»", QuoteService.PaymentText(QuoteService.Postpay), totals);

        var pdf = QuoteService.Render(model, options);

        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.Equal(1, PdfPages(pdf));
        var text = Squash(PdfText(pdf));
        foreach (var expected in new[]
                 {
                     "Softline", "119021, город Москва", "info@softline.com", "www.softline.ru",
                     "Куда: ООО «Ромашка»", "Исх. № КП-20261126-0007 от 26.11.2026.", "Уважаемый заказчик!",
                     "ПАО «Софтлайн» предлагает Вашему вниманию коммерческое предложение",
                     "Артикул", "Наименование", "Кол-во", "Цена, руб.", "Сумма, руб.", "В т.ч. НДС,",
                     "19579", "MDaemon Messaging Server", "120 500,00", "21 729,51",
                     "31337", "Astra Linux", "15 000,00", "30 000,00", "без НДС",
                     "Итого", "150 500,00",
                     "Цена указана с учетом всех налогов", "Условия оплаты: Постоплата.",
                     "Срок поставки: 1–3 рабочих дня, электронная поставка.",
                     "Срок действия коммерческого предложения - до 06.12.2026.",
                     "Бондаренко Александр", "Директор департамента",
                 })
        {
            Assert.Contains(Squash(expected), text);
        }

        Assert.DoesNotContain(Squash("нет на складе"), text);

        // T-533: a position not in stock is sold; the delivery term says a manager confirms it.
        var outOfStock = Squash(PdfText(QuoteService.Render(model with { OutOfStock = true }, options)));
        Assert.Contains(Squash("по позициям, которых нет на складе, — подтвердит менеджер."), outOfStock);

        // The quote is final: no "draft" plate or watermark.
        Assert.DoesNotContain(Squash("Черновик"), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Long_quote_flows_onto_more_pages()
    {
        var items = Enumerable.Range(1, 40)
            .Select(i => (new QuoteOffer(i, $"Позиция с длинным названием номер {i}", 100m * i, i % 2 == 0), 1))
            .ToList();
        var totals = QuoteCalculator.Calculate(items, 22m, true);
        var model = new QuoteDocumentModel("КП-20261126-0008", new DateOnly(2026, 11, 26), new DateOnly(2026, 12, 6),
            "ООО «Ромашка»", "Предоплата", totals);

        var pdf = QuoteService.Render(model, new QuoteOptions());

        Assert.True(PdfPages(pdf) > 1);
        Assert.Contains(Squash("82 000,00"), Squash(PdfText(pdf)));
    }
}
