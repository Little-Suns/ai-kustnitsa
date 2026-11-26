using Catalog.Quotes;

namespace Catalog.Tests;

public sealed class QuoteCalculatorTests
{
    private static QuoteOffer Offer(long id, decimal price, bool registry = false) => new(id, $"Позиция {id}", price, registry);

    [Fact]
    public void Regular_offers_include_vat_22_of_122_and_totals_are_sums_of_lines()
    {
        var totals = QuoteCalculator.Calculate([(Offer(1, 1000m), 2), (Offer(2, 333.33m), 3)], 22m, true);

        Assert.Equal(2000m, totals.Lines[0].Sum);
        Assert.Equal(360.66m, totals.Lines[0].Vat); // 2000 × 22 / 122 = 360.655…
        Assert.Equal(999.99m, totals.Lines[1].Sum);
        Assert.Equal(180.33m, totals.Lines[1].Vat); // 999.99 × 22 / 122 = 180.326…
        Assert.Equal(2999.99m, totals.Total);
        Assert.Equal(540.99m, totals.Vat);
        Assert.False(totals.AllExempt);
    }

    [Fact]
    public void Registry_software_is_without_vat()
    {
        var totals = QuoteCalculator.Calculate([(Offer(1, 15000m, registry: true), 4)], 22m, true);

        Assert.Equal(60000m, totals.Total);
        Assert.Null(totals.Lines[0].Vat);
        Assert.Equal(0m, totals.Vat);
        Assert.True(totals.AllExempt);
    }

    [Fact]
    public void Mixed_quote_counts_vat_only_for_taxable_lines()
    {
        var totals = QuoteCalculator.Calculate([(Offer(1, 61000m), 1), (Offer(2, 15000m, registry: true), 2)], 22m, true);

        Assert.Equal(91000m, totals.Total);
        Assert.Equal(11000m, totals.Lines[0].Vat);
        Assert.Null(totals.Lines[1].Vat);
        Assert.Equal(11000m, totals.Vat);
        Assert.False(totals.AllExempt);
    }

    [Fact]
    public void Rate_and_exemption_come_from_settings()
    {
        var totals = QuoteCalculator.Calculate([(Offer(1, 1200m), 1), (Offer(2, 1200m, registry: true), 1)], 20m, false);

        Assert.Equal(200m, totals.Lines[0].Vat);
        Assert.Equal(200m, totals.Lines[1].Vat);
        Assert.Equal(400m, totals.Vat);
    }

    [Theory]
    [InlineData("Группа Астра DCImanager Infrastructure (обновления и техническая поддержка, с НДС), Сертификат техподдержки и")]
    [InlineData("Astra Linux, сертификат техподдержки на 1 год")]
    [InlineData("РЕД ОС, поддержка уровня Стандарт")]
    [InlineData("Внедрение МойОфис — услуги специалиста")]
    [InlineData("Kaspersky, С НДС")]
    public void Registry_position_that_is_a_service_or_says_with_vat_is_not_exempt(string name)
    {
        var totals = QuoteCalculator.Calculate([(new QuoteOffer(503172, name, 17080m, InRuRegistry: true), 1)], 22m, true);

        Assert.Equal(3080m, totals.Lines[0].Vat); // 17 080 × 22 / 122
        Assert.False(totals.AllExempt);
    }

    [Fact]
    public void Not_exempt_markers_are_configurable()
    {
        var offer = new QuoteOffer(1, "Astra Linux, установка", 1220m, InRuRegistry: true);

        Assert.Null(QuoteCalculator.Calculate([(offer, 1)], 22m, true).Lines[0].Vat);
        Assert.Equal(220m, QuoteCalculator.Calculate([(offer, 1)], 22m, true, ["установк"]).Lines[0].Vat);
    }
}
