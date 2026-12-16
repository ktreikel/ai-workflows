using System.Globalization;
using InvoiceApp.Data;

namespace InvoiceApp.Services;

/// <summary>InvoiceExtraction (mudeli vastus) ⇄ InvoiceData (andmebaas). Reeglid (InvoiceFilter, VatClassifier) töötavad InvoiceExtraction'iga.</summary>
public static class Mapping
{
    public static InvoiceData ToData(this InvoiceExtraction x) => new()
    {
        DocumentType = x.DocumentType,
        SupplierName = Clean(x.SupplierName),
        SupplierRegCode = Clean(x.SupplierRegCode),
        SupplierCountry = Clean(x.SupplierCountry)?.ToUpperInvariant() is { Length: 2 } c ? c : null,
        SupplierVatNumber = Clean(x.SupplierVatNumber),
        BuyerName = Clean(x.BuyerName),
        BuyerRegCode = Clean(x.BuyerRegCode),
        InvoiceNumber = Clean(x.InvoiceNumber),
        InvoiceDate = ParseDate(x.InvoiceDate),
        SupplyDate = ParseDate(x.SupplyDate),
        Currency = Clean(x.Currency)?.ToUpperInvariant(),
        NetAmount = x.NetAmount,
        VatAmount = x.VatAmount,
        TotalAmount = x.TotalAmount,
        ReverseChargeMentioned = x.ReverseChargeMentioned,
        Notes = Clean(x.Notes),
    };

    public static InvoiceExtraction ToExtraction(this InvoiceData d) => new()
    {
        DocumentType = d.DocumentType,
        SupplierName = d.SupplierName,
        SupplierRegCode = d.SupplierRegCode,
        SupplierCountry = d.SupplierCountry,
        SupplierVatNumber = d.SupplierVatNumber,
        BuyerName = d.BuyerName,
        BuyerRegCode = d.BuyerRegCode,
        InvoiceNumber = d.InvoiceNumber,
        InvoiceDate = d.InvoiceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        SupplyDate = d.SupplyDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
        Currency = d.Currency,
        NetAmount = d.NetAmount,
        VatAmount = d.VatAmount,
        TotalAmount = d.TotalAmount,
        ReverseChargeMentioned = d.ReverseChargeMentioned,
        Notes = d.Notes ?? "",
    };

    /// <summary>
    /// Käibemaksu käsitlus EUROdes. Kui arve on muus valuutas ja kurss on teada, teisendatakse summad
    /// EKP kursiga ja selgitusse lisatakse algne summa ning kurss (raamatupidaja näeb, millest arvutati).
    /// </summary>
    public static VatLine Vat(this Document doc)
    {
        var line = VatClassifier.Classify(doc.EurData(), doc.Direction);
        return doc.EurNote() is { } note ? line with { Explanation = $"{line.Explanation} {note}" } : line;
    }

    /// <summary>Arve andmed eurodes (kui kurss on olemas), muidu algsed.</summary>
    public static InvoiceExtraction EurData(this Document doc)
    {
        var x = doc.Data.ToExtraction();
        if (doc.Rate() is not { } rate)
            return x;
        x.NetAmount = x.NetAmount is { } n ? rate.ToEur(n) : null;
        x.VatAmount = x.VatAmount is { } v ? rate.ToEur(v) : null;
        x.TotalAmount = x.TotalAmount is { } t ? rate.ToEur(t) : null;
        x.Currency = "EUR";
        return x;
    }

    public static InvoiceCollector.Currency.ExchangeRate? Rate(this Document doc) =>
        doc is { EurRate: { } r, EurRateDate: { } d } && doc.Data.Currency is { } c && c != "EUR"
            ? new InvoiceCollector.Currency.ExchangeRate(c, d, r)
            : null;

    public static string? EurNote(this Document doc) =>
        doc.Rate() is { } rate && doc.Data.TotalAmount is { } total
            ? $"Algselt {total.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("et-EE"))} {rate.Currency}, {rate.Describe()}."
            : null;

    /// <summary>Kas arve on muus valuutas ja kurss puudub (siis KMD hinnangusse ei lähe).</summary>
    public static bool NeedsRate(this Document doc) =>
        doc.Data.Currency is { } c && c != "EUR" && doc.Rate() is null;

    /// <summary>Teine pool: ostuarvel tarnija, müügiarvel klient.</summary>
    public static string? Counterparty(this Document doc) =>
        doc.Direction == InvoiceDirection.Sale ? doc.Data.BuyerName : doc.Data.SupplierName;

    static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    static DateOnly? ParseDate(string? s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
