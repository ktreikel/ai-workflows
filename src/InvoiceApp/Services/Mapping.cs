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
        Currency = d.Currency,
        NetAmount = d.NetAmount,
        VatAmount = d.VatAmount,
        TotalAmount = d.TotalAmount,
        ReverseChargeMentioned = d.ReverseChargeMentioned,
        Notes = d.Notes ?? "",
    };

    public static VatLine Vat(this Document doc) => VatClassifier.Classify(doc.Data.ToExtraction(), doc.Direction);

    /// <summary>Teine pool: ostuarvel tarnija, müügiarvel klient.</summary>
    public static string? Counterparty(this Document doc) =>
        doc.Direction == InvoiceDirection.Sale ? doc.Data.BuyerName : doc.Data.SupplierName;

    static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    static DateOnly? ParseDate(string? s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
