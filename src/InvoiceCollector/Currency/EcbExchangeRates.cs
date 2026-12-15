using System.Globalization;

namespace InvoiceCollector.Currency;

// ─────────────────────────────────────────────────────────────────────────────
// Valuutakursid Euroopa Keskpangast (EKP). Käibemaksuseaduse järgi kasutatakse välisvaluuta
// ümberarvestamisel EKP euro kurssi käibe tekkimise päeval (KMS § 11) – praktikas arve kuupäeval.
//
// EKP avaldab kursid tööpäeviti (~16:00 Kesk-Euroopa aja järgi). Nädalavahetusel/pühal
// kasutatakse viimast avaldatud kurssi enne seda päeva.
//
// Allikas: EKP andmeportaali avalik API (SDMX), ei vaja võtit:
//   https://data-api.ecb.europa.eu/service/data/EXR/D.USD.EUR.SP00.A?startPeriod=…&endPeriod=…&format=csvdata
// Kurss tähendab: 1 EUR = X valuutat → euro summa = summa / X.
// ─────────────────────────────────────────────────────────────────────────────

public sealed record ExchangeRate(string Currency, DateOnly Date, decimal Rate)
{
    /// <summary>Summa eurodes, ümardatud sendini.</summary>
    public decimal ToEur(decimal amount) => Math.Round(amount / Rate, 2, MidpointRounding.AwayFromZero);

    public string Describe() =>
        $"1 EUR = {Rate.ToString("0.####", CultureInfo.GetCultureInfo("et-EE"))} {Currency} (EKP {Date:dd.MM.yyyy})";
}

public sealed class EcbExchangeRates(HttpClient http)
{
    public const string BaseUrl = "https://data-api.ecb.europa.eu/service/data/EXR";

    /// <summary>Mitu päeva tagasi otsitakse viimast avaldatud kurssi (pühad, nädalavahetused).</summary>
    public const int LookbackDays = 10;

    public static string Url(string currency, DateOnly from, DateOnly to) =>
        $"{BaseUrl}/D.{currency.ToUpperInvariant()}.EUR.SP00.A?startPeriod={from:yyyy-MM-dd}&endPeriod={to:yyyy-MM-dd}&format=csvdata";

    /// <summary>Kõik päevakursid vahemikus (EKP ei avalda nädalavahetustel – need puuduvad).</summary>
    public async Task<IReadOnlyList<ExchangeRate>> GetRangeAsync(string currency, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (!IsCurrencyCode(currency))
            throw new ArgumentException($"Vigane valuutakood: {currency}", nameof(currency));

        using var response = await http.GetAsync(Url(currency, from, to), ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return [];   // EKP ei avalda seda valuutat või perioodil pole andmeid
        response.EnsureSuccessStatusCode();
        return ParseCsv(currency.ToUpperInvariant(), await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>Kurss päeval <paramref name="date"/> või viimane avaldatud enne seda.</summary>
    public async Task<ExchangeRate?> GetAsync(string currency, DateOnly date, CancellationToken ct = default)
    {
        var rates = await GetRangeAsync(currency, date.AddDays(-LookbackDays), date, ct);
        return Pick(rates, date);
    }

    public static ExchangeRate? Pick(IEnumerable<ExchangeRate> rates, DateOnly date) =>
        rates.Where(r => r.Date <= date && r.Date >= date.AddDays(-LookbackDays)).MaxBy(r => r.Date);

    /// <summary>SDMX CSV: päis + read; vajalikud veerud TIME_PERIOD ja OBS_VALUE.</summary>
    public static IReadOnlyList<ExchangeRate> ParseCsv(string currency, string csv)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2)
            return [];

        var header = lines[0].Split(',');
        var dateIndex = Array.IndexOf(header, "TIME_PERIOD");
        var valueIndex = Array.IndexOf(header, "OBS_VALUE");
        if (dateIndex < 0 || valueIndex < 0)
            throw new FormatException("EKP vastuses puuduvad veerud TIME_PERIOD/OBS_VALUE.");

        var result = new List<ExchangeRate>();
        foreach (var line in lines.Skip(1))
        {
            var cells = line.Split(',');
            if (cells.Length <= Math.Max(dateIndex, valueIndex))
                continue;
            if (DateOnly.TryParseExact(cells[dateIndex], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) &&
                decimal.TryParse(cells[valueIndex], NumberStyles.Number, CultureInfo.InvariantCulture, out var rate) && rate > 0)
                result.Add(new ExchangeRate(currency, date, rate));
        }
        return result;
    }

    public static bool IsCurrencyCode(string? code) => code is { Length: 3 } && code.All(char.IsAsciiLetter);
}
