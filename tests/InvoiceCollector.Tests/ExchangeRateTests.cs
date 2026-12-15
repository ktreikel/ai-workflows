using InvoiceCollector.Currency;

namespace InvoiceCollector.Tests;

public class EcbExchangeRateTests
{
    // EKP andmeportaali SDMX CSV vastuse kuju (lühendatud)
    const string Csv = """
        KEY,FREQ,CURRENCY,CURRENCY_DENOM,EXR_TYPE,EXR_SUFFIX,TIME_PERIOD,OBS_VALUE,OBS_STATUS
        EXR.D.USD.EUR.SP00.A,D,USD,EUR,SP00,A,2026-11-05,1.0812,A
        EXR.D.USD.EUR.SP00.A,D,USD,EUR,SP00,A,2026-11-06,1.0832,A
        EXR.D.USD.EUR.SP00.A,D,USD,EUR,SP00,A,2026-11-09,1.0790,A
        """;

    [Fact]
    public void Parses_sdmx_csv()
    {
        var rates = EcbExchangeRates.ParseCsv("USD", Csv);

        Assert.Equal(3, rates.Count);
        Assert.Equal(new ExchangeRate("USD", new DateOnly(2026, 11, 6), 1.0832m), rates[1]);
    }

    [Fact]
    public void Weekend_uses_last_published_rate()
    {
        var rates = EcbExchangeRates.ParseCsv("USD", Csv);

        // 8. november 2026 on pühapäev → reede 6. novembri kurss
        Assert.Equal(new DateOnly(2026, 11, 6), EcbExchangeRates.Pick(rates, new DateOnly(2026, 11, 8))!.Date);
        Assert.Equal(1.0790m, EcbExchangeRates.Pick(rates, new DateOnly(2026, 11, 9))!.Rate);
        Assert.Null(EcbExchangeRates.Pick(rates, new DateOnly(2026, 11, 1)));   // enne esimest kurssi
    }

    [Fact]
    public void Converts_to_eur_and_describes_the_source()
    {
        var rate = new ExchangeRate("USD", new DateOnly(2026, 11, 6), 1.0832m);

        Assert.Equal(246.49m, rate.ToEur(267.00m));
        Assert.Equal("1 EUR = 1,0832 USD (EKP 06.11.2026)", rate.Describe());
    }

    [Fact]
    public void Url_points_to_ecb_data_portal() =>
        Assert.Equal(
            "https://data-api.ecb.europa.eu/service/data/EXR/D.USD.EUR.SP00.A?startPeriod=2026-10-28&endPeriod=2026-11-07&format=csvdata",
            EcbExchangeRates.Url("usd", new DateOnly(2026, 10, 28), new DateOnly(2026, 11, 7)));

    [Theory]
    [InlineData("USD", true)]
    [InlineData("EU", false)]
    [InlineData("US$", false)]
    [InlineData("../", false)]
    public void Currency_code_is_validated(string code, bool ok) => Assert.Equal(ok, EcbExchangeRates.IsCurrencyCode(code));
}
