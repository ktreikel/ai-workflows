using System.Globalization;
using System.Text.Json.Nodes;

namespace InvoiceCollector.EArveldaja;

/// <summary>Kuhu ostuarve kulu läheb: e-arveldaja ostuartikkel ja selle kulukonto (tarnija kaupa meelde jäetud).</summary>
public sealed record CostAccount(int PurchaseArticleId, int AccountId, bool ReverseChargeGoods = false);

/// <summary>
/// Arve üks rida: osa summast oma kulukontole ja/või oma KM määraga. VatRate null = arvuta KM summast
/// (0 → KM-ita rida). Summad arve valuutas.
/// </summary>
public sealed record BookingLine(string? Title, decimal Net, decimal? VatRate, decimal Vat, CostAccount Cost);

/// <param name="JournalDate">Kande (käibe) kuupäev – määrab KMD kuu e-arveldajas.</param>
/// <param name="EurRate">1 EUR = X välisvaluutas (EKP), sama kokkulepe mis e-arveldajas; EUR-i puhul null.</param>
public sealed record PurchaseBooking(
    int ClientId,
    string SupplierName,
    string InvoiceNumber,
    DateOnly InvoiceDate,
    DateOnly JournalDate,
    string Currency,
    decimal? EurRate,
    decimal Net,
    decimal Vat,
    decimal Total,
    VatTreatment Treatment,
    CostAccount Cost,
    bool CompanyVatRegistered,
    string Title,
    IReadOnlyList<BookingLine>? Lines = null);

/// <summary>
/// Ostuarve → e-arveldaja ostuarve kirje. Reeglid (e-arveldaja API, kontrollitud avatud lähtekoodiga
/// e-arveldaja-mcp projekti järgi): tavaline sisendkäibemaks = määr ("24") + KM konto 1510 + KM artikkel 1;
/// pöördmaksustamine = määr "0", KM konto ja artikkel tühjad, reversed_vat_id 1 (teenus) või 7 (kaup);
/// KM-ita = määr "-". Mitte-KMKR ettevõte: kogu summa kuluks, KM artikkel 11.
/// Kui andmed ei luba kindlalt otsustada, ei saadeta – põhjus tagastatakse inimesele.
/// </summary>
public static class PurchaseInvoiceMapper
{
    public const int InputVatAccount = 1510;
    static readonly decimal[] Rates = [24m, 22m, 13m, 9m, 5m];

    public static (JsonObject? Invoice, string? Refusal) Map(PurchaseBooking b)
    {
        if (b.Net < 0 || b.Total <= 0)
            return (null, "Kreeditarve või nullsumma – sisesta e-arveldajas käsitsi.");
        if (string.IsNullOrWhiteSpace(b.InvoiceNumber))
            return (null, "Arve number puudub.");
        if (b.Currency != "EUR" && b.EurRate is null)
            return (null, "Valuutakurss puudub.");

        IReadOnlyList<BookingLine> lines;
        if (b.Lines is { Count: > 0 } given)
        {
            if (given.Sum(l => l.Net) != b.Net || given.Sum(l => l.Vat) != b.Vat)
                return (null, $"Ridade summa ({Money(given.Sum(l => l.Net))} + KM {Money(given.Sum(l => l.Vat))}) ei klapi arvega ({Money(b.Net)} + KM {Money(b.Vat)}). Paranda read arve lehel.");
            lines = given;
        }
        else
        {
            // Ilma ridadeta = üks rida kogu arve ulatuses tarnija vaikimisi kulukontole. Kui KM-i maha ei arvata,
            // on kulu kogusumma (ka siis, kui arve neto + KM ümardamise tõttu kogusummast veidi erineb).
            var deductible = b.CompanyVatRegistered && b.Treatment == VatTreatment.DomesticInputVat;
            lines = [new BookingLine(null, deductible ? b.Net : b.Total - b.Vat, null, b.Vat, b.Cost)];
        }

        var items = new JsonArray();
        var chargedVat = 0m;   // arve päise KM: ainult see, mis maha arvatakse (pöördmaks ja kuluks läinud KM = 0)
        var itemNets = new List<decimal>();
        foreach (var line in lines)
        {
            var title = lines.Count > 1 && !string.IsNullOrWhiteSpace(line.Title) ? line.Title!
                : string.IsNullOrWhiteSpace(b.Title) ? b.SupplierName : b.Title;
            var (item, vat, refusal) = MapLine(b, line, title, lines.Count > 1);
            if (item is null)
                return (null, refusal);
            items.Add(item);
            itemNets.Add((decimal)item["total_net_price"]!);
            chargedVat += vat;
        }

        var itemNet = itemNets.Sum();
        var gross = itemNet + chargedVat;
        var invoice = new JsonObject
        {
            ["clients_id"] = b.ClientId,
            ["client_name"] = Cut(b.SupplierName, 200),
            ["number"] = Cut(b.InvoiceNumber, 40),
            ["create_date"] = b.InvoiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["journal_date"] = b.JournalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["term_days"] = 0,
            ["cl_currencies_id"] = b.Currency,
            ["vat_price"] = chargedVat,
            ["gross_price"] = gross,
            ["notes"] = "Arved-rakendusest",
            ["items"] = items,
        };
        if (b.Currency != "EUR")
        {
            // Välisvaluuta: summad ka eurodes (EKP kurss: 1 EUR = X valuutat).
            var rate = b.EurRate!.Value;
            var baseGross = Math.Round(gross / rate, 2, MidpointRounding.AwayFromZero);
            var baseNet = 0m;
            for (var i = 0; i < items.Count; i++)
            {
                var baseItem = Math.Round(itemNets[i] / rate, 2, MidpointRounding.AwayFromZero);
                items[i]!["base_total_net_price"] = baseItem;
                baseNet += baseItem;
            }
            invoice["currency_rate"] = rate;
            invoice["base_net_price"] = baseNet;
            invoice["base_vat_price"] = baseGross - baseNet;
            invoice["base_gross_price"] = baseGross;
        }
        return (invoice, null);
    }

    /// <returns>e-arveldaja rida ja sellelt maha arvatav KM (või keeldumise põhjus).</returns>
    static (JsonObject? Item, decimal ChargedVat, string? Refusal) MapLine(PurchaseBooking b, BookingLine line, string title, bool split)
    {
        JsonObject item;
        var where = split ? $"Rida „{title}“: " : "";
        if (!b.CompanyVatRegistered)
        {
            // Ettevõte pole KMKR: käibemaks on osa kulust.
            item = Item(title, line.Cost, net: line.Net + line.Vat);
            item["vat_rate_dropdown"] = "-";
            item["cl_vat_articles_id"] = 11;
            return (item, 0m, null);
        }

        switch (b.Treatment)
        {
            case VatTreatment.DomesticInputVat:
                if (line.Vat == 0 && line.VatRate is null or 0)
                {
                    // KM-ita rida KM-iga arvel (nt maksuvaba teenus, riigilõiv).
                    item = Item(title, line.Cost, net: line.Net);
                    item["vat_rate_dropdown"] = "-";
                    return (item, 0m, null);
                }
                var rate = line.VatRate is { } given
                    ? (Rates.Contains(given) && Math.Abs(Math.Round(line.Net * given / 100m, 2) - line.Vat) <= 0.05m ? given : (decimal?)null)
                    : RateOf(line.Net, line.Vat);
                if (rate is null)
                    return (null, 0m, split
                        ? $"{where}KM {Money(line.Vat)} ei klapi määraga {(line.VatRate is { } r ? r.ToString(CultureInfo.InvariantCulture) + "%" : "")} ({Money(line.Net)} pealt)."
                        : $"KM {Money(line.Vat)} ei klapi ühegi määraga ({Money(line.Net)} pealt) – arvel võib olla mitu määra. Ava arve ja jaga see ridadeks.");
                item = Item(title, line.Cost, net: line.Net);
                item["vat_rate_dropdown"] = rate.Value.ToString(CultureInfo.InvariantCulture);
                item["vat_accounts_id"] = InputVatAccount;
                item["cl_vat_articles_id"] = 1;
                if (Math.Round(line.Net * rate.Value / 100m, 2) != line.Vat)
                {
                    // Arve KM erineb ümardamise tõttu neto × määr-ist – anna rea KM ja bruto ette, muidu summad ei klapi.
                    item["vat_amount"] = line.Vat;
                    item["project_no_vat_gross_price"] = line.Net + line.Vat;
                }
                return (item, line.Vat, null);
            case VatTreatment.NoVat or VatTreatment.ForeignVatCharged:
                // KM-ita või välisriigi KM (seda Eestis maha ei arvata) – kogu summa on kulu.
                item = Item(title, line.Cost, net: line.Net + line.Vat);
                item["vat_rate_dropdown"] = "-";
                return (item, 0m, null);
            case VatTreatment.EuReverseCharge or VatTreatment.NonEuReverseCharge:
                item = Item(title, line.Cost, net: line.Net + line.Vat);
                item["vat_rate_dropdown"] = "0";
                item["reversed_vat_id"] = line.Cost.ReverseChargeGoods ? 7 : 1;
                return (item, 0m, null);
            default:
                return (null, 0m, "Käibemaksu käsitlus pole selge – vaata arve üle.");
        }
    }

    static string Money(decimal d) => d.ToString("N2", CultureInfo.InvariantCulture);

    static JsonObject Item(string title, CostAccount cost, decimal net) => new()
    {
        ["custom_title"] = Cut(title, 200),
        ["cl_purchase_articles_id"] = cost.PurchaseArticleId,
        ["purchase_accounts_id"] = cost.AccountId,
        ["amount"] = 1,
        ["unit_net_price"] = net,
        ["total_net_price"] = net,
    };

    /// <summary>KM määr, mille järgi KM = neto × määr (sendi täpsusega, ümardamisvaru 2 senti).</summary>
    public static decimal? RateOf(decimal net, decimal vat)
    {
        if (net <= 0 || vat <= 0)
            return null;
        foreach (var r in Rates)
        {
            if (Math.Abs(Math.Round(net * r / 100m, 2) - vat) <= 0.02m)
                return r;
        }
        return null;
    }

    /// <summary>e-arveldaja riigikood on kolmetäheline (EST, FIN …).</summary>
    public static string? Country3(string? iso2) => (iso2?.Trim().ToUpperInvariant()) switch
    {
        null or "" or "EE" => "EST",
        "FI" => "FIN", "LV" => "LVA", "LT" => "LTU", "SE" => "SWE", "DE" => "DEU", "PL" => "POL", "DK" => "DNK",
        "NL" => "NLD", "BE" => "BEL", "FR" => "FRA", "IE" => "IRL", "LU" => "LUX", "AT" => "AUT", "ES" => "ESP",
        "IT" => "ITA", "PT" => "PRT", "CZ" => "CZE", "SK" => "SVK", "SI" => "SVN", "HU" => "HUN", "RO" => "ROU",
        "BG" => "BGR", "HR" => "HRV", "GR" or "EL" => "GRC", "CY" => "CYP", "MT" => "MLT",
        "NO" => "NOR", "IS" => "ISL", "CH" => "CHE", "GB" or "UK" => "GBR", "US" => "USA", "CA" => "CAN",
        "AU" => "AUS", "CN" => "CHN", "JP" => "JPN", "SG" => "SGP", "IL" => "ISR", "UA" => "UKR", "IN" => "IND",
        var other => other.Length == 3 && other.All(char.IsAsciiLetterUpper) ? other : null,
    };

    static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
