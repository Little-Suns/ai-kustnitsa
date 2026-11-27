using Catalog.Quotes;

namespace Catalog.Tests;

// T-534: ИНН and КПП of the customer in the quote («Заказчик», as in an order). Checksums per the FNS algorithm.
public sealed class RequisitesTests
{
    [Theory]
    [InlineData("7707083893", true)]    // organization, 10 digits
    [InlineData("500100732259", true)]  // individual entrepreneur / person, 12 digits
    [InlineData("7707083894", false)]   // wrong check digit
    [InlineData("500100732258", false)] // wrong second check digit
    [InlineData("770708389", false)]
    [InlineData("77070838931", false)]
    [InlineData("77070838a3", false)]
    public void Inn_checksum(string inn, bool valid) => Assert.Equal(valid, Requisites.IsValidInn(inn));

    [Theory]
    [InlineData("773601001", true)]
    [InlineData("7736AB001", true)]  // positions 5–6 may be letters
    [InlineData("77360100", false)]
    [InlineData("77360100A", false)]
    [InlineData("7736ab001", false)]
    public void Kpp_format(string kpp, bool valid) => Assert.Equal(valid, Requisites.IsValidKpp(kpp));
}
