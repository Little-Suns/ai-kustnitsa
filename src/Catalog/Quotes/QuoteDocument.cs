using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Catalog.Quotes;

public sealed record QuoteDocumentModel(
    string Number,
    DateOnly Date,
    DateOnly ValidUntil,
    string CustomerName,
    string PaymentText,
    QuoteTotals Totals);

// The quote PDF, laid out after materials/kp-template.pdf. No logo image, stamp or signature: the company name and
// the signer are plain text, and every page carries the "draft" mark until a manager checks the quote.
public sealed class QuoteDocument(QuoteDocumentModel model, QuoteOptions options) : IDocument
{
    public const string ExemptText = "без НДС";

    private static readonly NumberFormatInfo Money = new()
    {
        NumberDecimalSeparator = ",",
        NumberGroupSeparator = " ",
        NumberGroupSizes = [3],
    };

    private const string Accent = "#B0182C";

    public static string FormatMoney(decimal value) => value.ToString("N2", Money);

    public static string FormatDate(DateOnly date) => date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    public DocumentMetadata GetMetadata() => new()
    {
        Title = $"Коммерческое предложение {model.Number}",
        Author = options.LegalName,
        Subject = options.DraftMark,
    };

    public void Compose(IDocumentContainer container)
    {
        container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.MarginHorizontal(40);
            page.MarginVertical(36);
            page.DefaultTextStyle(t => t.FontFamily(QuoteFonts.Family).FontSize(10).FontColor(Colors.Black));

            page.Header().Element(ComposeHeader);
            page.Content().Element(ComposeContent);
            page.Footer().AlignCenter().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(8).FontColor(Colors.Grey.Darken1));
                t.Span($"{model.Number} · стр. ");
                t.CurrentPageNumber();
                t.Span(" из ");
                t.TotalPages();
            });

            // Diagonal "draft" watermark over every page.
            page.Foreground().AlignMiddle().AlignCenter().Rotate(-35).Text(options.DraftMark)
                .FontSize(30).Bold().FontColor("#26B0182C");
        });
    }

    private void ComposeHeader(IContainer container)
    {
        container.Column(column =>
        {
            column.Item().Background("#FDECEE").Border(1).BorderColor(Accent).PaddingVertical(4).AlignCenter()
                .Text(options.DraftMark.ToUpperInvariant()).FontSize(9).Bold().FontColor(Accent);

            column.Item().PaddingTop(12).Row(row =>
            {
                row.RelativeItem(1.1f).Column(left =>
                {
                    left.Item().Text(options.CompanyName).FontSize(30).Bold().FontColor(Accent);
                    left.Item().PaddingTop(6).Column(lines =>
                    {
                        foreach (var line in options.Address.Split('\n').Append(options.Contacts).Append(options.Sites))
                        {
                            lines.Item().Text(line).FontSize(9.5f).FontColor(Colors.Grey.Darken3);
                        }
                    });
                });

                row.RelativeItem(1f).PaddingTop(16).Column(right =>
                {
                    right.Item().AlignRight().Text($"Куда: {model.CustomerName}");
                    right.Item().PaddingTop(10).AlignRight().Text($"Исх. № {model.Number} от {FormatDate(model.Date)}.");
                });
            });
        });
    }

    private void ComposeContent(IContainer container)
    {
        container.PaddingTop(36).Column(column =>
        {
            column.Spacing(4);
            column.Item().AlignCenter().Text("Уважаемый заказчик!");
            column.Item().PaddingTop(8).PaddingBottom(10).AlignCenter()
                .Text($"{options.LegalName} предлагает Вашему вниманию коммерческое предложение на следующих условиях:");

            column.Item().Element(ComposeTable);

            column.Item().PaddingTop(12).PaddingLeft(30).Column(terms =>
            {
                terms.Spacing(2);
                terms.Item().Text("Цена указана с учетом всех налогов, сборов, и других обязательных платежей.");
                if (model.Totals.Lines.Any(l => l.Vat is null))
                {
                    terms.Item().Text("Позиции «без НДС» — программное обеспечение из реестра российского ПО, НДС не облагается " +
                                      "(подп. 26 п. 2 ст. 149 НК РФ).");
                }

                terms.Item().Text($"Условия оплаты: {model.PaymentText}.");
                terms.Item().Text($"Срок поставки: {options.DeliveryTerm}.");
                terms.Item().Text($"Срок действия коммерческого предложения - до {FormatDate(model.ValidUntil)}.");
            });

            column.Item().PaddingTop(60).PaddingLeft(30).ShowEntire().Column(signer =>
            {
                signer.Item().Text(options.SignerName);
                signer.Item().Text(options.SignerTitle);
            });
        });
    }

    private void ComposeTable(IContainer container)
    {
        var totals = model.Totals;
        container.Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                c.RelativeColumn(1.1f);
                c.RelativeColumn(3.4f);
                c.RelativeColumn(0.9f);
                c.RelativeColumn(1.3f);
                c.RelativeColumn(1.4f);
                c.RelativeColumn(1.3f);
            });

            table.Header(h =>
            {
                foreach (var title in new[] { "Артикул", "Наименование", "Кол-во", "Цена, руб.", "Сумма, руб.", "В т.ч. НДС, руб." })
                {
                    h.Cell().Element(Cell).AlignCenter().Text(title).Bold();
                }
            });

            foreach (var line in totals.Lines)
            {
                table.Cell().Element(Cell).AlignCenter().Text(line.OfferId.ToString(CultureInfo.InvariantCulture));
                table.Cell().Element(Cell).Text(line.Name);
                table.Cell().Element(Cell).AlignCenter().Text(line.Qty.ToString(CultureInfo.InvariantCulture));
                table.Cell().Element(Cell).AlignRight().Text(FormatMoney(line.Price));
                table.Cell().Element(Cell).AlignRight().Text(FormatMoney(line.Sum));
                table.Cell().Element(Cell).AlignRight().Text(line.Vat is { } vat ? FormatMoney(vat) : ExemptText);
            }

            table.Cell().Element(Cell);
            table.Cell().Element(Cell).AlignCenter().Text("Итого").Bold();
            table.Cell().Element(Cell);
            table.Cell().Element(Cell);
            table.Cell().Element(Cell).AlignRight().Text(FormatMoney(totals.Total)).Bold();
            table.Cell().Element(Cell).AlignRight().Text(totals.AllExempt ? ExemptText : FormatMoney(totals.Vat)).Bold();
        });

        static IContainer Cell(IContainer c) =>
            c.Border(0.75f).BorderColor(Colors.Black).PaddingVertical(7).PaddingHorizontal(4).MinHeight(30).AlignMiddle();
    }
}
