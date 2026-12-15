using System.Globalization;
using System.Text;

namespace InvoiceCollector;

/// <summary>
/// Tehinguread CSV-na raamatupidajale. Eesti Excel avab selle topeltklõpsuga õigesti:
/// semikoolon eraldajaks, koma kümnendmärgiks, UTF-8 BOM (muidu „õ“ läheb katki).
/// </summary>
public static class VatCsv
{
    static readonly CultureInfo Estonian = CultureInfo.GetCultureInfo("et-EE");

    public static readonly string[] Header =
    [
        "Liik", "Kuupäev", "Tarnija", "Ostja", "Riik", "Reg.kood", "KMKR", "Arve nr", "Dokument", "Valuuta",
        "Ilma KM-ta", "KM", "Kokku", "KM määr", "KM käsitlus (soovitus)",
        "Müügi KM", "Sisendkäibemaks", "Pöördmaksustatav KM", "Kontrolli", "Selgitus", "Fail",
    ];

    public static byte[] Build(IEnumerable<(InvoiceExtraction Data, VatLine Vat, string FileName)> rows) =>
        Build(rows.Select(r => (InvoiceDirection.Purchase, r.Data, r.Vat, r.FileName)));

    public static byte[] Build(IEnumerable<(InvoiceDirection Direction, InvoiceExtraction Data, VatLine Vat, string FileName)> rows)
    {
        var sb = new StringBuilder();
        AppendRow(sb, Header);
        foreach (var (direction, x, vat, file) in rows)
        {
            AppendRow(sb,
            [
                direction == InvoiceDirection.Sale ? "Müük" : "Ost",
                x.InvoiceDate, x.SupplierName, x.BuyerName, vat.Country, x.SupplierRegCode, x.SupplierVatNumber, x.InvoiceNumber,
                x.DocumentType.ToString(), vat.Currency,
                Num(x.NetAmount), Num(x.VatAmount), Num(x.TotalAmount), Rate(x),
                VatClassifier.Label(vat.Treatment), Num(vat.OutputVat), Num(vat.InputVat), Num(vat.ReverseChargeVat),
                vat.NeedsAttention ? "JAH" : "", vat.Explanation, file,
            ]);
        }

        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    static string? Num(decimal? value) => value?.ToString("0.00", Estonian);

    /// <summary>KM määr arvutatakse summadest (mudelilt ei küsita – üks valikuline väli vähem).</summary>
    static string? Rate(InvoiceExtraction x) =>
        x is { NetAmount: { } net and not 0, VatAmount: { } vat } ? Math.Round(vat / net * 100).ToString("0", Estonian) + "%" : null;

    static void AppendRow(StringBuilder sb, IEnumerable<string?> fields)
    {
        sb.Append(string.Join(';', fields.Select(Escape)));
        sb.Append("\r\n");
    }

    /// <summary>RFC 4180: jutumärgid ümber, kui väljas on eraldaja, jutumärk või reavahetus.</summary>
    static string Escape(string? field)
    {
        if (string.IsNullOrEmpty(field))
            return "";
        // Excel käivitab =, +, -, @ algusega lahtri valemina – tarnija nimi ei tohi olla valem.
        if (field[0] is '=' or '+' or '@' && !decimal.TryParse(field, NumberStyles.Number, Estonian, out _))
            field = "'" + field;
        return field.IndexOfAny([';', '"', '\r', '\n']) >= 0
            ? "\"" + field.Replace("\"", "\"\"") + "\""
            : field;
    }
}
