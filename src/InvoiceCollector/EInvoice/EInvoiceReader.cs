using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;

namespace InvoiceCollector.EInvoice;

// ─────────────────────────────────────────────────────────────────────────────
// E-arve = arve masinloetava XML-ina. Kui see on olemas, pole AI-d vaja: andmed on juba
// struktureeritud ja 100% täpsed. Toetatud vormingud:
//
//   UBL 2.1 (EN 16931, Peppol BIS 3)         <Invoice> / <CreditNote>
//   UN/CEFACT CII (EN 16931, Factur-X,       <CrossIndustryInvoice>
//                  ZUGFeRD, XRechnung)
//   Eesti e-arve (EVS 923 / Pangaliidu)      <E_Invoice><Invoice>…
//
// Factur-X/ZUGFeRD PDF-is on XML PDF-i SEES (manusena) – ExtractEmbeddedXml leiab selle.
// Nimeruume ei kontrollita rangelt (local-name), sest saatjate failid on erinevad.
// ─────────────────────────────────────────────────────────────────────────────

public sealed record EInvoiceResult(InvoiceExtraction Data, string Format);

public static class EInvoiceReader
{
    /// <summary>Loeb e-arve XML-i. null, kui see pole tuntud e-arve vorming (siis loeb AI).</summary>
    public static EInvoiceResult? TryRead(byte[] xml)
    {
        XDocument doc;
        try
        {
            using var stream = new MemoryStream(xml);
            // DTD keelatud: kaitse XML-i rünnakute (XXE, „billion laughs“) eest – fail tuleb võõralt saatjalt.
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }

        var root = doc.Root;
        if (root is null)
            return null;

        var result = root.Name.LocalName switch
        {
            "Invoice" or "CreditNote" when root.Name.NamespaceName.Contains("ubl", StringComparison.OrdinalIgnoreCase)
                => new EInvoiceResult(ReadUbl(root), "e-arve (UBL)"),
            "CrossIndustryInvoice" => new EInvoiceResult(ReadCii(root), "e-arve (CII)"),
            "E_Invoice" when Child(root, "Invoice") is { } invoice => new EInvoiceResult(ReadEstonian(invoice), "e-arve (Eesti)"),
            _ => null,
        };

        // Ilma kogusummata pole see kasutatav arve – las AI vaatab (või inimene).
        return result?.Data.TotalAmount is null ? null : result;
    }

    /// <summary>Factur-X / ZUGFeRD / XRechnung: XML-failid PDF-i manustena.</summary>
    public static IReadOnlyList<byte[]> ExtractEmbeddedXml(byte[] pdf)
    {
        try
        {
            using var document = PdfDocument.Open(pdf);
            if (!document.Advanced.TryGetEmbeddedFiles(out var files))
                return [];
            return files.Where(f => f.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .Select(f => f.Bytes.ToArray())
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [];   // vigane või krüpteeritud PDF – AI proovib
        }
    }

    public static bool LooksLikeXml(byte[] data)
    {
        var i = 0;
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            i = 3; // UTF-8 BOM
        while (i < data.Length && char.IsWhiteSpace((char)data[i]))
            i++;
        return i < data.Length && data[i] == '<';
    }

    // ── UBL 2.1 ──────────────────────────────────────────────────────────────

    static InvoiceExtraction ReadUbl(XElement root)
    {
        var isCredit = root.Name.LocalName == "CreditNote" || Text(root, "InvoiceTypeCode") == "381";
        var currency = Text(root, "DocumentCurrencyCode");
        var supplier = Path(root, "AccountingSupplierParty", "Party");
        var customer = Path(root, "AccountingCustomerParty", "Party");
        var totals = Child(root, "LegalMonetaryTotal");

        // TaxTotal võib olla kaks korda (dokumendi valuutas ja arvestusvaluutas) – võta dokumendi valuutas.
        var vat = Children(root, "TaxTotal").Select(t => Child(t, "TaxAmount"))
            .FirstOrDefault(a => a is not null && (currency is null || (string?)a.Attribute("currencyID") == currency));

        return Signed(isCredit, new InvoiceExtraction
        {
            DocumentType = isCredit ? DocumentType.CreditNote : DocumentType.Invoice,
            SupplierName = Text(supplier, "PartyLegalEntity", "RegistrationName") ?? Text(supplier, "PartyName", "Name"),
            SupplierRegCode = Text(supplier, "PartyLegalEntity", "CompanyID"),
            SupplierVatNumber = Text(supplier, "PartyTaxScheme", "CompanyID"),
            SupplierCountry = Text(supplier, "PostalAddress", "Country", "IdentificationCode"),
            BuyerName = Text(customer, "PartyLegalEntity", "RegistrationName") ?? Text(customer, "PartyName", "Name"),
            BuyerRegCode = Text(customer, "PartyLegalEntity", "CompanyID"),
            InvoiceNumber = Text(root, "ID"),
            InvoiceDate = Text(root, "IssueDate"),
            Currency = currency,
            NetAmount = Amount(Child(totals, "TaxExclusiveAmount")),
            VatAmount = Amount(vat),
            TotalAmount = Amount(Child(totals, "TaxInclusiveAmount")) ?? Amount(Child(totals, "PayableAmount")),
            ReverseChargeMentioned = root.Descendants().Any(e => e.Name.LocalName == "TaxCategory" && Text(e, "ID") == "AE"),
            Notes = "",
            SupplyDate = Text(root, "Delivery", "ActualDeliveryDate") ?? Text(root, "InvoicePeriod", "EndDate") ?? "",
            VatLines = Breakdown(Children(root, "TaxTotal")
                .FirstOrDefault(t => currency is null || (string?)Child(t, "TaxAmount")?.Attribute("currencyID") == currency)
                is { } total
                ? Children(total, "TaxSubtotal").Select(t => (Percent(Text(t, "TaxCategory", "Percent")), Amount(Child(t, "TaxableAmount")), Amount(Child(t, "TaxAmount"))))
                : []),
        });
    }

    // ── UN/CEFACT CII (Factur-X, ZUGFeRD) ────────────────────────────────────

    static InvoiceExtraction ReadCii(XElement root)
    {
        var header = Child(root, "ExchangedDocument");
        var isCredit = Text(header, "TypeCode") == "381";
        var transaction = Child(root, "SupplyChainTradeTransaction");
        var agreement = Child(transaction, "ApplicableHeaderTradeAgreement");
        var settlement = Child(transaction, "ApplicableHeaderTradeSettlement");
        var seller = Child(agreement, "SellerTradeParty");
        var buyer = Child(agreement, "BuyerTradeParty");
        var sums = Child(settlement, "SpecifiedTradeSettlementHeaderMonetarySummation");
        var currency = Text(settlement, "InvoiceCurrencyCode");

        var vat = Children(sums, "TaxTotalAmount")
            .FirstOrDefault(a => currency is null || a.Attribute("currencyID") is null || (string?)a.Attribute("currencyID") == currency);

        return Signed(isCredit, new InvoiceExtraction
        {
            DocumentType = isCredit ? DocumentType.CreditNote : DocumentType.Invoice,
            SupplierName = Text(seller, "Name"),
            SupplierRegCode = Text(seller, "SpecifiedLegalOrganization", "ID"),
            SupplierVatNumber = Children(seller, "SpecifiedTaxRegistration").Select(r => Child(r, "ID"))
                .FirstOrDefault(id => (string?)id?.Attribute("schemeID") == "VA")?.Value.Trim(),
            SupplierCountry = Text(seller, "PostalTradeAddress", "CountryID"),
            BuyerName = Text(buyer, "Name"),
            BuyerRegCode = Text(buyer, "SpecifiedLegalOrganization", "ID"),
            InvoiceNumber = Text(header, "ID"),
            InvoiceDate = CiiDate(Text(header, "IssueDateTime", "DateTimeString")),
            Currency = currency,
            NetAmount = Amount(Child(sums, "TaxBasisTotalAmount")),
            VatAmount = Amount(vat),
            TotalAmount = Amount(Child(sums, "GrandTotalAmount")) ?? Amount(Child(sums, "DuePayableAmount")),
            ReverseChargeMentioned = Children(settlement, "ApplicableTradeTax").Any(t => Text(t, "CategoryCode") == "AE"),
            Notes = "",
            SupplyDate = CiiDate(Text(transaction, "ApplicableHeaderTradeDelivery", "ActualDeliverySupplyChainEvent", "OccurrenceDateTime", "DateTimeString")
                                 ?? Text(settlement, "BillingSpecifiedPeriod", "EndDateTime", "DateTimeString")) ?? "",
            VatLines = Breakdown(Children(settlement, "ApplicableTradeTax")
                .Select(t => (Percent(Text(t, "RateApplicablePercent")), Amount(Child(t, "BasisAmount")), Amount(Child(t, "CalculatedAmount"))))),
        });
    }

    /// <summary>CII kuupäev on formaadis 102 = YYYYMMDD.</summary>
    static string? CiiDate(string? value) =>
        DateOnly.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : value;

    // ── Eesti e-arve ─────────────────────────────────────────────────────────

    static InvoiceExtraction ReadEstonian(XElement invoice)
    {
        var parties = Child(invoice, "InvoiceParties");
        var seller = Child(parties, "SellerParty");
        var buyer = Child(parties, "BuyerParty");
        var info = Child(invoice, "InvoiceInformation");
        var sums = Child(invoice, "InvoiceSumGroup");
        var isCredit = (string?)Child(info, "Type")?.Attribute("type") == "CRE";

        return Signed(isCredit, new InvoiceExtraction
        {
            DocumentType = isCredit ? DocumentType.CreditNote : DocumentType.Invoice,
            SupplierName = Text(seller, "Name"),
            SupplierRegCode = Text(seller, "RegNumber"),
            SupplierVatNumber = Text(seller, "VATRegNumber"),
            SupplierCountry = CountryCode(Text(seller, "ContactData", "LegalAddress", "Country") ?? Text(seller, "ContactData", "MailAddress", "Country"))
                ?? (Text(seller, "VATRegNumber")?.StartsWith("EE", StringComparison.OrdinalIgnoreCase) == true ? "EE" : null),
            BuyerName = Text(buyer, "Name"),
            BuyerRegCode = Text(buyer, "RegNumber"),
            InvoiceNumber = Text(info, "InvoiceNumber"),
            InvoiceDate = Text(info, "InvoiceDate"),
            Currency = Text(sums, "Currency") ?? "EUR",
            NetAmount = Amount(Child(sums, "InvoiceSum")),
            VatAmount = Amount(Child(sums, "TotalVATSum")),
            TotalAmount = Amount(Child(sums, "TotalSum")),
            ReverseChargeMentioned = invoice.Descendants().Any(e => e.Name.LocalName == "CategoryCode" && e.Value.Trim() == "AE"),
            Notes = "",
            SupplyDate = Text(info, "PeriodEndDate") ?? "",
            VatLines = Breakdown(Children(sums, "VAT")
                .Select(v => (Percent(Text(v, "VATRate")), Amount(Child(v, "SumBeforeVAT")), Amount(Child(v, "VATSum"))))),
        });
    }

    /// <summary>Eesti e-arvel võib riik olla nimena („Eesti“) – teisendame koodiks.</summary>
    static string? CountryCode(string? value) => value?.Trim() switch
    {
        null or "" => null,
        { Length: 2 } code => code.ToUpperInvariant(),
        var name when name.Equals("Eesti", StringComparison.OrdinalIgnoreCase) || name.Equals("Estonia", StringComparison.OrdinalIgnoreCase) => "EE",
        _ => null,
    };

    // ── Abimeetodid ──────────────────────────────────────────────────────────

    /// <summary>Kreeditarve summad negatiivseks (meie kokkulepe), olenemata sellest, kuidas saatja need kirjutas.</summary>
    static InvoiceExtraction Signed(bool isCredit, InvoiceExtraction x)
    {
        if (!isCredit)
            return x;
        x.NetAmount = x.NetAmount is null ? null : -Math.Abs(x.NetAmount.Value);
        x.VatAmount = x.VatAmount is null ? null : -Math.Abs(x.VatAmount.Value);
        x.TotalAmount = x.TotalAmount is null ? null : -Math.Abs(x.TotalAmount.Value);
        x.VatLines = x.VatLines.Select(l => l with { Net = -Math.Abs(l.Net), Vat = -Math.Abs(l.Vat) }).ToList();
        return x;
    }

    /// <summary>
    /// KM jaotus määrade kaupa. Ainult siis, kui määru on vähemalt kaks ja kõik summad on loetavad –
    /// üks määr ei vaja jaotust, osaline jaotus oleks eksitav.
    /// </summary>
    static List<VatRateLine> Breakdown(IEnumerable<(decimal? Rate, decimal? Net, decimal? Vat)> rows)
    {
        var list = rows.ToList();
        if (list.Count < 2 || list.Any(r => r.Net is null || r.Vat is null))
            return [];
        var lines = list
            .GroupBy(r => r.Rate is > 0 ? r.Rate : null)
            .Select(g => new VatRateLine(g.Key, g.Sum(r => r.Net!.Value), g.Sum(r => r.Vat!.Value)))
            .ToList();
        return lines.Count < 2 ? [] : lines;
    }

    static decimal? Percent(string? value) =>
        decimal.TryParse(value?.Trim().TrimEnd('%'), NumberStyles.Number, CultureInfo.InvariantCulture, out var p) ? p : null;

    static XElement? Child(XElement? parent, string localName) =>
        parent?.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    static IEnumerable<XElement> Children(XElement? parent, string localName) =>
        parent?.Elements().Where(e => e.Name.LocalName == localName) ?? [];

    static XElement? Path(XElement? start, params string[] names)
    {
        var current = start;
        foreach (var name in names)
            current = Child(current, name);
        return current;
    }

    static string? Text(XElement? start, params string[] names) =>
        Path(start, names)?.Value.Trim() is { Length: > 0 } s ? s : null;

    static decimal? Amount(XElement? element) =>
        decimal.TryParse(element?.Value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
}

/// <summary>
/// Kõigepealt e-arve (XML või PDF-i sisse peidetud XML) – täpne ja tasuta. Kui seda pole, loeb AI.
/// AI luuakse alles vajadusel: e-arve lugemiseks pole API võtit vaja.
/// </summary>
public sealed class EInvoiceFirstExtractor(Func<IInvoiceExtractor> fallback) : IInvoiceExtractor
{
    public Task<ExtractionOutcome> ExtractAsync(MailAttachment document, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        IReadOnlyList<byte[]> candidates = EInvoiceReader.LooksLikeXml(document.Data)
            ? [document.Data]
            : EInvoiceReader.ExtractEmbeddedXml(document.Data);

        foreach (var xml in candidates)
        {
            if (EInvoiceReader.TryRead(xml) is { } result)
                return Task.FromResult(new ExtractionOutcome(result.Data, TokenUsage.Zero, stopwatch.Elapsed, result.Format));
        }

        if (EInvoiceReader.LooksLikeXml(document.Data))
            throw new InvoiceExtractionException("See XML ei ole tuntud e-arve (UBL, CII või Eesti e-arve) või sellel puudub kogusumma.");

        return fallback().ExtractAsync(document, cancellationToken);
    }

    public static bool IsEInvoice(string? model) => model?.StartsWith("e-arve", StringComparison.Ordinal) == true;
}
