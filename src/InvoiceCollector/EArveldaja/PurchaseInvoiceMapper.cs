using System.Globalization;
using System.Text.Json.Nodes;

namespace InvoiceCollector.EArveldaja;

/// <summary>Kuhu ostuarve kulu läheb: e-arveldaja ostuartikkel ja selle kulukonto (tarnija kaupa meelde jäetud).</summary>
public sealed record CostAccount(int PurchaseArticleId, int AccountId, bool ReverseChargeGoods = false);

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
    string Title);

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

        JsonObject item;
        if (!b.CompanyVatRegistered)
        {
            // Ettevõte pole KMKR: käibemaks on osa kulust.
            item = Item(b, net: b.Total);
            item["vat_rate_dropdown"] = "-";
            item["cl_vat_articles_id"] = 11;
        }
        else
        {
            switch (b.Treatment)
            {
                case VatTreatment.DomesticInputVat:
                    var rate = RateOf(b.Net, b.Vat);
                    if (rate is null)
                        return (null, $"KM {b.Vat.ToString("N2", CultureInfo.InvariantCulture)} ei klapi ühegi määraga ({b.Net.ToString("N2", CultureInfo.InvariantCulture)} pealt) – arvel võib olla mitu määra. Sisesta e-arveldajas käsitsi.");
                    item = Item(b, net: b.Net);
                    item["vat_rate_dropdown"] = rate.Value.ToString(CultureInfo.InvariantCulture);
                    item["vat_accounts_id"] = InputVatAccount;
                    item["cl_vat_articles_id"] = 1;
                    break;
                case VatTreatment.NoVat:
                    item = Item(b, net: b.Total);
                    item["vat_rate_dropdown"] = "-";
                    break;
                case VatTreatment.EuReverseCharge or VatTreatment.NonEuReverseCharge:
                    item = Item(b, net: b.Total);
                    item["vat_rate_dropdown"] = "0";
                    item["reversed_vat_id"] = b.Cost.ReverseChargeGoods ? 7 : 1;
                    break;
                case VatTreatment.ForeignVatCharged:
                    // Välisriigi KM-i Eestis maha ei arvata – kogu summa on kulu.
                    item = Item(b, net: b.Total);
                    item["vat_rate_dropdown"] = "-";
                    break;
                default:
                    return (null, "Käibemaksu käsitlus pole selge – vaata arve üle.");
            }
        }

        var invoice = new JsonObject
        {
            ["clients_id"] = b.ClientId,
            ["client_name"] = Cut(b.SupplierName, 200),
            ["number"] = Cut(b.InvoiceNumber, 40),
            ["create_date"] = b.InvoiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["journal_date"] = b.JournalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["term_days"] = 0,
            ["cl_currencies_id"] = b.Currency,
            ["notes"] = "Arved-rakendusest",
            ["items"] = new JsonArray(item),
        };
        if (b.Currency != "EUR")
            invoice["currency_rate"] = b.EurRate;
        return (invoice, null);
    }

    static JsonObject Item(PurchaseBooking b, decimal net) => new()
    {
        ["custom_title"] = Cut(string.IsNullOrWhiteSpace(b.Title) ? b.SupplierName : b.Title, 200),
        ["cl_purchase_articles_id"] = b.Cost.PurchaseArticleId,
        ["purchase_accounts_id"] = b.Cost.AccountId,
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
