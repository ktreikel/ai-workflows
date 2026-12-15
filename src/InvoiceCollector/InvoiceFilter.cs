using System.Globalization;
using System.Text;

namespace InvoiceCollector;

/// <summary>
/// Otsustab koodis – deterministlikult ja testitavalt –, kas dokument läheb raamatupidajale.
/// Mudel ainult luges dokumendi; siin on ärireeglid.
/// </summary>
public static class InvoiceFilter
{
    static readonly DocumentType[] AccountingDocuments = [DocumentType.Invoice, DocumentType.CreditNote, DocumentType.Receipt];

    public static FilterDecision Decide(InvoiceExtraction doc, MailAttachment source, CompanyIdentity us, Period period)
    {
        // 1. Kas see on kuludokument? Meeldetuletus viitab olemasolevale arvele, pakkumine ei ole kulu.
        if (!AccountingDocuments.Contains(doc.DocumentType))
            return FilterDecision.Skip($"ei ole kuludokument ({Wire(doc.DocumentType)})");

        // 2. Kas ostja oleme meie?
        var buyer = MatchBuyer(doc, us);
        if (buyer == BuyerMatch.Other)
            return FilterDecision.Skip($"ostja on {doc.BuyerName ?? doc.BuyerRegCode ?? "keegi teine"}");

        // 3. Kas kuulub sellesse perioodi? Arve kuupäev; kui see puudub, siis kirja saabumise päev.
        var hasDate = DateOnly.TryParseExact(doc.InvoiceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var invoiceDate);
        var date = hasDate ? invoiceDate : Period.ToTallinnDate(source.Received);
        if (!period.Contains(date))
            return FilterDecision.Skip($"kuupäev {date:yyyy-MM-dd} ei ole perioodis {period.Key}");

        // 4. Kas kõik vajalik on olemas?
        if (buyer == BuyerMatch.Unknown)
            return FilterDecision.Review("ostja puudub dokumendist – kas see on ettevõtte kulu?");
        if (doc.TotalAmount is null)
            return FilterDecision.Review("kogusumma jäi tuvastamata");
        if (!hasDate)
            return FilterDecision.Review("arve kuupäev jäi tuvastamata (kasutasin kirja saabumise päeva)");

        // 🧩 HARJUTUS 2.3 (docs/02): lisa reegel(id). Näiteks:
        //   • summa üle 1000 € → Review („suur kulu, kontrolli üle“)?
        //   • NetAmount + VatAmount ≠ TotalAmount → Review (mudel luges summa valesti)?
        //   • kreeditarve ilma viiteta algsele arvele?
        // Kirjuta iga reegli jaoks test (InvoiceFilterTests.cs).

        return FilterDecision.Include(buyer == BuyerMatch.ByRegCode ? "ostja registrikood klapib" : "ostja nimi klapib");
    }

    public enum BuyerMatch { ByRegCode, ByName, Unknown, Other }

    /// <summary>
    /// Registrikood on kõige usaldusväärsem. Kui see on dokumendis, otsustab AINULT see –
    /// „Bildermann Ehitus OÜ“ on teine ettevõte, kuigi nimi on sarnane.
    /// </summary>
    public static BuyerMatch MatchBuyer(InvoiceExtraction doc, CompanyIdentity us)
    {
        var regCode = Digits(doc.BuyerRegCode);
        if (regCode.Length > 0)
            return regCode == Digits(us.RegCode) ? BuyerMatch.ByRegCode : BuyerMatch.Other;

        if (string.IsNullOrWhiteSpace(doc.BuyerName))
            return BuyerMatch.Unknown;

        return NormalizeName(doc.BuyerName) == NormalizeName(us.Name) ? BuyerMatch.ByName : BuyerMatch.Other;
    }

    /// <summary>„Bilderman Grupp OÜ“, „BILDERMAN GRUPP O.Ü.“, „Bilderman grupp osaühing“ → „bildermangrupp“.</summary>
    public static string NormalizeName(string name)
    {
        var lower = name.ToLowerInvariant();
        foreach (var suffix in new[] { "osaühing", "aktsiaselts", "oü", "o.ü.", "as", "ou", "ltd", "llc", "gmbh" })
            lower = System.Text.RegularExpressions.Regex.Replace(lower, $@"(?<![\p{{L}}]){System.Text.RegularExpressions.Regex.Escape(suffix)}(?![\p{{L}}])", " ");

        var sb = new StringBuilder();
        foreach (var c in lower.Normalize(NormalizationForm.FormC))
            if (char.IsLetterOrDigit(c))
                sb.Append(c);
        return sb.ToString();
    }

    static string Digits(string? value) => new((value ?? "").Where(char.IsDigit).ToArray());

    static string Wire(DocumentType t) => System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(t.ToString());
}
