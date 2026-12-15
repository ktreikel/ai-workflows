using InvoiceApp.Data;
using InvoiceCollector.Currency;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Services;

public interface IExchangeRates
{
    /// <summary>EKP kurss päeval või viimane avaldatud enne seda; null, kui ei saa (võrk maas, tundmatu valuuta).</summary>
    Task<ExchangeRate?> GetAsync(string currency, DateOnly date, CancellationToken ct = default);
}

/// <summary>EKP kursid andmebaasi vahemäluga: iga kuupäeva küsitakse EKP-lt ainult üks kord.</summary>
public sealed class ExchangeRateService(IDbContextFactory<AppDbContext> dbFactory, IHttpClientFactory httpClients, ILogger<ExchangeRateService> log) : IExchangeRates
{
    public const string HttpClientName = "ecb";

    public async Task<ExchangeRate?> GetAsync(string currency, DateOnly date, CancellationToken ct = default)
    {
        currency = currency.Trim().ToUpperInvariant();
        if (currency == "EUR" || !EcbExchangeRates.IsCurrencyCode(currency))
            return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var from = date.AddDays(-EcbExchangeRates.LookbackDays);
        var cached = await db.ExchangeRates.AsNoTracking()
            .Where(r => r.Currency == currency && r.Date >= from && r.Date <= date)
            .OrderByDescending(r => r.Date).FirstOrDefaultAsync(ct);
        // Vahemälus olev kurss kehtib, kui see on täpselt sellest päevast või kui vahepeal olid ainult puhkepäevad
        // (kontrollime EKP-lt, kui vahemälu kurss on rohkem kui 3 päeva vana).
        if (cached is not null && date.DayNumber - cached.Date.DayNumber <= 3)
            return new ExchangeRate(currency, cached.Date, cached.Rate);

        try
        {
            var rates = await new EcbExchangeRates(httpClients.CreateClient(HttpClientName)).GetRangeAsync(currency, from, date, ct);
            foreach (var r in rates)
            {
                if (!await db.ExchangeRates.AnyAsync(x => x.Currency == r.Currency && x.Date == r.Date, ct))
                    db.ExchangeRates.Add(new ExchangeRateEntry { Currency = r.Currency, Date = r.Date, Rate = r.Rate });
            }
            await db.SaveChangesAsync(ct);
            return EcbExchangeRates.Pick(rates, date) ?? (cached is null ? null : new ExchangeRate(currency, cached.Date, cached.Rate));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or FormatException)
        {
            log.LogWarning(ex, "EKP kursi päring ebaõnnestus ({Currency} {Date})", currency, date);
            return cached is null ? null : new ExchangeRate(currency, cached.Date, cached.Rate);
        }
    }
}
