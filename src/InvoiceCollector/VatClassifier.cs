using System.Globalization;

namespace InvoiceCollector;

// ─────────────────────────────────────────────────────────────────────────────
// Käibemaksu käsitlus iga arve kohta – KOOD otsustab, mitte mudel.
//
// Mudel loeb arvelt fakte (riik, KMKR, KM summa, pöördmaksustamise märge).
// Siin on reeglid, mis neist faktidest teevad soovituse raamatupidajale.
// See on SOOVITUS: raamatupidaja kontrollib ja kannab KMD õigetele ridadele.
// KMD ridade numbreid siin meelega pole – 2027 muutub KMD andmepõhiseks.
// ─────────────────────────────────────────────────────────────────────────────

public enum VatTreatment
{
    /// <summary>Eesti tarnija, arvel KM → sisendkäibemaks.</summary>
    DomesticInputVat,

    /// <summary>Arvel KM-i pole (tarnija pole KMKR, maksuvaba käive) → midagi deklareerida pole.</summary>
    NoVat,

    /// <summary>Teise EL riigi tarnija, KM-ita → pöördmaksustamine.</summary>
    EuReverseCharge,

    /// <summary>EL-i välise tarnija teenus, KM-ita → pöördmaksustamine.</summary>
    NonEuReverseCharge,

    /// <summary>Välismaa tarnija lisas oma riigi KM-i → Eesti KMD-s maha ei arvata.</summary>
    ForeignVatCharged,

    /// <summary>Andmetest ei saa otsustada (riik või KM summa puudub, vastuolu).</summary>
    Unknown,

    /// <summary>Meie müügiarve koos KM-iga → käibemaks tasumisele.</summary>
    SaleWithVat,

    /// <summary>Meie müügiarve ilma KM-ita (0% käive välismaale, maksuvaba…) → kontrolli.</summary>
    SaleWithoutVat,
}

/// <param name="InputVat">Sisendkäibemaks, mille võib (tõenäoliselt) maha arvata. Arve valuutas.</param>
/// <param name="ReverseChargeVat">Pöördmaksustamisel juurde arvestatav KM. Arve valuutas.</param>
/// <param name="OutputVat">Müügiarvelt tasumisele kuuluv KM. Arve valuutas.</param>
public sealed record VatLine(
    VatTreatment Treatment,
    string? Country,
    string Currency,
    decimal? InputVat,
    decimal? ReverseChargeVat,
    string Explanation,
    bool NeedsAttention,
    decimal? OutputVat = null);

public static class VatClassifier
{
    /// <summary>Eesti KM standardmäär: 22% kuni 30.06.2025, alates 01.07.2025 24% (emta.ee).</summary>
    public static decimal StandardRate(DateOnly? supplyDate) =>
        supplyDate is { } d && d < new DateOnly(2025, 7, 1) ? 0.22m : 0.24m;

    static readonly HashSet<string> Eu = new(StringComparer.OrdinalIgnoreCase)
    {
        "AT", "BE", "BG", "HR", "CY", "CZ", "DK", "EE", "FI", "FR", "DE", "GR", "HU", "IE",
        "IT", "LV", "LT", "LU", "MT", "NL", "PL", "PT", "RO", "SK", "SI", "ES", "SE",
    };

    public static VatLine Classify(InvoiceExtraction x, InvoiceDirection direction) =>
        direction == InvoiceDirection.Sale ? ClassifySale(x) : Classify(x);

    /// <summary>
    /// Müügiarve. Ostja riiki skeem ei küsi (valikuliste väljade eelarve!), seega otsustame KM summa järgi:
    /// KM-iga arve → käive 24% (või arvel olev määr); KM-ita → 0% käive või maksuvaba, inimene kontrollib.
    /// </summary>
    public static VatLine ClassifySale(InvoiceExtraction x)
    {
        var currency = x.Currency?.Trim().ToUpperInvariant() is { Length: > 0 } c ? c : "?";
        var attentionCurrency = currency != "EUR";
        var suffix = attentionCurrency ? $" Summad on {currency}-s – KMD jaoks teisenda eurodeks." : "";

        return VatCharged(x) switch
        {
            true => new VatLine(VatTreatment.SaleWithVat, "EE", currency, null, null,
                "Müügiarve koos KM-iga → käibemaks tasumisele." + suffix, attentionCurrency,
                OutputVat: x.VatAmount ?? x.TotalAmount - x.NetAmount),
            false => new VatLine(VatTreatment.SaleWithoutVat, null, currency, null, null,
                "Müügiarve ilma KM-ita: teenus/kaup välismaale (0% käive, EL-i ettevõttele ka VD aruanne) või maksuvaba käive – kontrolli." + suffix, true),
            null => new VatLine(VatTreatment.Unknown, null, currency, null, null, "Müügiarve KM summa pole selge.", true),
        };
    }

    public static VatLine Classify(InvoiceExtraction x)
    {
        var country = Country(x);
        var currency = x.Currency?.Trim().ToUpperInvariant() is { Length: > 0 } c ? c : "?";
        var vatCharged = VatCharged(x);

        if (country is null)
            return Line(VatTreatment.Unknown, "Tarnija riik pole arvelt selge.", attention: true);
        if (vatCharged is null)
            return Line(VatTreatment.Unknown, "Käibemaksu summa pole arvelt selge.", attention: true);

        if (country == "EE")
        {
            if (x.ReverseChargeMentioned)
                return Line(VatTreatment.Unknown, "Eesti siseriiklik pöördmaksustamine (nt kinnisasi, vääris- või vanametall) – erijuhtum.", attention: true);

            return vatCharged.Value
                ? Line(VatTreatment.DomesticInputVat, "Eesti arve koos KM-iga → sisendkäibemaks.", input: x.VatAmount ?? x.TotalAmount - x.NetAmount)
                : Line(VatTreatment.NoVat, "Arvel KM-i pole (tarnija pole KMKR või maksuvaba käive).");
        }

        if (vatCharged.Value)
        {
            var hint = Eu.Contains(country)
                ? " Anna tarnijale oma KMKR number – siis peaks arve tulema pöördmaksustatuna."
                : "";
            return Line(VatTreatment.ForeignVatCharged, $"Tarnija ({country}) lisas oma riigi KM-i – seda Eesti KMD-s maha ei arvata.{hint}", attention: true);
        }

        var treatment = Eu.Contains(country) ? VatTreatment.EuReverseCharge : VatTreatment.NonEuReverseCharge;
        var rate = StandardRate(ParseDate(x.InvoiceDate));
        var reverseVat = x.NetAmount is { } net ? Math.Round(net * rate, 2, MidpointRounding.AwayFromZero) : (decimal?)null;
        var text = treatment == VatTreatment.EuReverseCharge
            ? $"EL tarnija ({country}) ilma KM-ita → pöördmaksustamine: KM {rate:P0} arvestatakse juurde ja ettevõtluses kasutamisel arvatakse sisendkäibemaksuna maha. Kaup ja teenus on KMD-s eri ridadel."
            : $"EL-i väline tarnija ({country}) ilma KM-ita → teenuse pöördmaksustamine: KM {rate:P0} arvestatakse juurde ja ettevõtluses kasutamisel arvatakse maha. Kauba import käib tolli kaudu.";

        return Line(treatment, text, input: reverseVat, reverse: reverseVat, attention: reverseVat is null);

        VatLine Line(VatTreatment t, string explanation, decimal? input = null, decimal? reverse = null, bool attention = false)
        {
            if (currency != "EUR" && (input is not null || reverse is not null))
            {
                explanation += $" Summad on {currency}-s – KMD jaoks teisenda eurodeks.";
                attention = true;
            }
            return new VatLine(t, country, currency, input, reverse, explanation, attention);
        }

        // 🧩 HARJUTUS 3.1 (docs/03): sõiduautoga seotud kuludelt (kütus, remont, liising)
        // on sisendkäibemaksu mahaarvamine üldjuhul 50%. Mudel peab selleks lugema uue fakti
        // (lisa InvoiceExtraction'isse väli), reegel tuleb siia ja test VatClassifierTests'i.
    }

    /// <summary>Riik mudeli vastusest; kui puudub, siis KMKR numbri eesliitest (EL → GR).</summary>
    public static string? Country(InvoiceExtraction x)
    {
        var fromField = Normalize(x.SupplierCountry);
        if (fromField is not null)
            return fromField;

        var vat = x.SupplierVatNumber?.Trim().ToUpperInvariant();
        return vat is { Length: > 2 } && char.IsLetter(vat[0]) && char.IsLetter(vat[1]) ? Normalize(vat[..2]) : null;

        static string? Normalize(string? code)
        {
            var c = code?.Trim().ToUpperInvariant();
            return c switch
            {
                null or "" => null,
                "EL" => "GR",
                "UK" => "GB",
                { Length: 2 } when c.All(char.IsLetter) => c,
                _ => null, // „Estonia“ vms – reegel nõuab koodi, ära arva
            };
        }
    }

    /// <summary>Kas arvel on KM? true/false; null kui ei saa aru.</summary>
    static bool? VatCharged(InvoiceExtraction x) => x.VatAmount switch
    {
        { } vat => vat != 0,
        null when x.NetAmount is { } net && x.TotalAmount is { } total => total != net,
        _ => null,
    };

    static DateOnly? ParseDate(string? s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public static string Label(VatTreatment t) => t switch
    {
        VatTreatment.DomesticInputVat => "Sisendkäibemaks (Eesti)",
        VatTreatment.NoVat => "KM-ita",
        VatTreatment.EuReverseCharge => "Pöördmaksustamine (EL)",
        VatTreatment.NonEuReverseCharge => "Pöördmaksustamine (EL-i väline)",
        VatTreatment.ForeignVatCharged => "Välisriigi KM (ei arvata maha)",
        VatTreatment.SaleWithVat => "Müük KM-iga",
        VatTreatment.SaleWithoutVat => "Müük KM-ita (0% / maksuvaba)",
        _ => "Vajab kontrolli",
    };

    public sealed record SummaryRow(VatTreatment Treatment, string Currency, int Count, decimal Net, decimal InputVat, decimal ReverseChargeVat, decimal OutputVat = 0);

    /// <summary>Kokkuvõte käsitluse ja valuuta kaupa (valuutasid ei liideta).</summary>
    public static IReadOnlyList<SummaryRow> Summarize(IEnumerable<(InvoiceExtraction Data, VatLine Vat)> rows) =>
        rows.GroupBy(r => (r.Vat.Treatment, r.Vat.Currency))
            .Select(g => new SummaryRow(g.Key.Treatment, g.Key.Currency, g.Count(),
                g.Sum(r => r.Data.NetAmount ?? 0),
                g.Sum(r => r.Vat.InputVat ?? 0),
                g.Sum(r => r.Vat.ReverseChargeVat ?? 0),
                g.Sum(r => r.Vat.OutputVat ?? 0)))
            .OrderBy(r => r.Treatment).ThenBy(r => r.Currency)
            .ToList();
}
