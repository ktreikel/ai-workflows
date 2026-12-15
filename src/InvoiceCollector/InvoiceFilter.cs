using System.Globalization;
using System.Text;

namespace InvoiceCollector;

/// <summary>
/// Otsustab koodis – deterministlikult ja testitavalt –, kas dokument läheb raamatupidajale
/// ja kas see on ostu- või müügiarve.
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

        // 2. Kas MÜÜJA oleme meie? Siis on see meie müügiarve (tavaliselt kaustas „Saadetud“).
        var seller = MatchSeller(doc, us);
        if (seller is PartyMatch.ByRegCode or PartyMatch.ByName)
            return DecideSale(doc, source, period, seller);

        // 3. Kas ostja oleme meie?
        var buyer = MatchBuyer(doc, us);
        if (buyer == PartyMatch.Other)
            return FilterDecision.Skip($"ostja on {doc.BuyerName ?? doc.BuyerRegCode ?? "keegi teine"}");

        // 4. Kas kuulub sellesse perioodi? Arve kuupäev; kui see puudub, siis kirja saabumise päev.
        if (OutsidePeriod(doc, source, period, out var hasDate) is { } outside)
            return outside;

        // 5. Kas kõik vajalik on olemas?
        if (buyer == PartyMatch.Unknown)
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

        return FilterDecision.Include(buyer == PartyMatch.ByRegCode ? "ostja registrikood klapib" : "ostja nimi klapib");
    }

    static FilterDecision DecideSale(InvoiceExtraction doc, MailAttachment source, Period period, PartyMatch seller)
    {
        if (OutsidePeriod(doc, source, period, out var hasDate) is { } outside)
            return outside with { Direction = InvoiceDirection.Sale };

        var decision =
            doc.TotalAmount is null ? FilterDecision.Review("müügiarve kogusumma jäi tuvastamata")
            : !hasDate ? FilterDecision.Review("müügiarve kuupäev jäi tuvastamata (kasutasin kirja päeva)")
            : string.IsNullOrWhiteSpace(doc.InvoiceNumber) ? FilterDecision.Review("müügiarve number jäi tuvastamata")
            : FilterDecision.Include(seller == PartyMatch.ByRegCode ? "müügiarve (müüja registrikood on meie)" : "müügiarve (müüja nimi on meie)");

        return decision with { Direction = InvoiceDirection.Sale };
    }

    static FilterDecision? OutsidePeriod(InvoiceExtraction doc, MailAttachment source, Period period, out bool hasDate)
    {
        hasDate = DateOnly.TryParseExact(doc.InvoiceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var invoiceDate);
        var date = hasDate ? invoiceDate : Period.ToTallinnDate(source.Received);
        return period.Contains(date) ? null : FilterDecision.Skip($"kuupäev {date:yyyy-MM-dd} ei ole perioodis {period.Key}");
    }

    public enum PartyMatch { ByRegCode, ByName, Unknown, Other }

    public static PartyMatch MatchBuyer(InvoiceExtraction doc, CompanyIdentity us) => Match(doc.BuyerRegCode, doc.BuyerName, us);

    public static PartyMatch MatchSeller(InvoiceExtraction doc, CompanyIdentity us) => Match(doc.SupplierRegCode, doc.SupplierName, us);

    /// <summary>
    /// Registrikood on kõige usaldusväärsem. Kui see on dokumendis, otsustab AINULT see –
    /// „Bildermann Ehitus OÜ“ on teine ettevõte, kuigi nimi on sarnane.
    /// </summary>
    static PartyMatch Match(string? regCodeText, string? name, CompanyIdentity us)
    {
        var regCode = Digits(regCodeText);
        if (regCode.Length > 0)
            return regCode == Digits(us.RegCode) ? PartyMatch.ByRegCode : PartyMatch.Other;

        if (string.IsNullOrWhiteSpace(name))
            return PartyMatch.Unknown;

        return NormalizeName(name) == NormalizeName(us.Name) ? PartyMatch.ByName : PartyMatch.Other;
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
