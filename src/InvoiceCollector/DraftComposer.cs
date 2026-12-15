using System.Globalization;
using System.Net;
using System.Text;
using MimeKit;

namespace InvoiceCollector;

/// <summary>Koostab raamatupidajale kirja: kokkuvõtte tabel + arved manustena.</summary>
public static class DraftComposer
{
    static readonly CultureInfo Estonian = CultureInfo.GetCultureInfo("et-EE");

    public static MimeMessage Compose(
        IReadOnlyList<ProcessedDocument> included,
        Period period,
        CompanyIdentity company,
        string to,
        string? from = null)
    {
        var message = new MimeMessage();
        if (from is not null)
            message.From.Add(MailboxAddress.Parse(from));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = $"{company.Name} ostuarved – {period.DisplayName}";

        var rows = included
            .Where(d => d.Extraction is not null)
            .OrderBy(d => d.Extraction!.Data.InvoiceDate)
            .ThenBy(d => d.Extraction!.Data.SupplierName)
            .ToList();

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = rows.Select(d => UniqueFileName(d, usedNames)).ToList();
        var vat = rows.Select(d => VatClassifier.Classify(d.Extraction!.Data)).ToList();
        var vatSummary = VatClassifier.Summarize(rows.Select((d, i) => (d.Extraction!.Data, vat[i])));

        var builder = new BodyBuilder
        {
            TextBody = TextBody(rows, vatSummary, period, company),
            HtmlBody = HtmlBody(rows, vatSummary, period, company),
        };

        for (var i = 0; i < rows.Count; i++)
            builder.Attachments.Add(files[i], rows[i].Source.Data, ContentType.Parse("application/pdf"));

        if (rows.Count > 0)
        {
            var csv = VatCsv.Build(rows.Select((d, i) => (d.Extraction!.Data, vat[i], files[i])));
            builder.Attachments.Add(CsvFileName(period), csv, ContentType.Parse("text/csv; charset=utf-8"));
        }

        message.Body = builder.ToMessageBody();
        return message;
    }

    /// <summary>Summad valuutade kaupa (EUR ja USD eraldi – neid ei liideta).</summary>
    public static IReadOnlyList<(string Currency, decimal Net, decimal Vat, decimal Total)> Totals(IEnumerable<ProcessedDocument> rows) =>
        rows.Where(d => d.Extraction is not null)
            .GroupBy(d => d.Extraction!.Data.Currency?.ToUpperInvariant() ?? "?")
            .Select(g => (g.Key,
                g.Sum(d => d.Extraction!.Data.NetAmount ?? 0),
                g.Sum(d => d.Extraction!.Data.VatAmount ?? 0),
                g.Sum(d => d.Extraction!.Data.TotalAmount ?? 0)))
            .OrderBy(t => t.Key)
            .ToList();

    public static string CsvFileName(Period period) => $"kaibemaks-{period.Key}.csv";

    const string VatDisclaimer = "Käibemaksu jaotus on automaatselt koostatud soovitus – palun kontrolli enne KMD esitamist. Iga arve rida koos selgitusega on CSV-manuses.";

    static string TextBody(IReadOnlyList<ProcessedDocument> rows, IReadOnlyList<VatClassifier.SummaryRow> vat, Period period, CompanyIdentity company)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Tere!");
        sb.AppendLine();
        sb.AppendLine($"Manuses on {company.Name} {period.DisplayName} ostuarved ({rows.Count} tk).");
        sb.AppendLine();
        foreach (var d in rows)
        {
            var x = d.Extraction!.Data;
            sb.AppendLine($"- {x.InvoiceDate ?? "?"}  {x.SupplierName ?? "?"}  nr {x.InvoiceNumber ?? "?"}  {Money(x.TotalAmount)} {x.Currency}");
        }
        sb.AppendLine();
        foreach (var t in Totals(rows))
            sb.AppendLine($"Kokku {t.Currency}: {Money(t.Net)} + KM {Money(t.Vat)} = {Money(t.Total)}");
        if (vat.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Käibemaks:");
            foreach (var v in vat)
                sb.AppendLine($"- {VatClassifier.Label(v.Treatment)} ({v.Count} tk): ilma KM-ta {Money(v.Net)} {v.Currency}" +
                              (v.InputVat != 0 ? $", sisendkäibemaks {Money(v.InputVat)}" : "") +
                              (v.ReverseChargeVat != 0 ? $", pöördmaksustatav KM {Money(v.ReverseChargeVat)}" : ""));
            sb.AppendLine(VatDisclaimer);
        }
        sb.AppendLine();
        sb.AppendLine("Lugupidamisega");
        return sb.ToString();
    }

    static string HtmlBody(IReadOnlyList<ProcessedDocument> rows, IReadOnlyList<VatClassifier.SummaryRow> vat, Period period, CompanyIdentity company)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        const string td = "style=\"padding:4px 10px;border-bottom:1px solid #ddd\"";
        const string tdR = "style=\"padding:4px 10px;border-bottom:1px solid #ddd;text-align:right\"";

        var sb = new StringBuilder();
        sb.Append("<p>Tere!</p>");
        sb.Append($"<p>Manuses on {E(company.Name)} {E(period.DisplayName)} ostuarved ({rows.Count} tk).</p>");
        sb.Append("<table style=\"border-collapse:collapse;font-family:Arial,sans-serif;font-size:14px\">");
        sb.Append($"<tr><th {td}>Kuupäev</th><th {td}>Tarnija</th><th {td}>Arve nr</th><th {tdR}>Ilma KM-ta</th><th {tdR}>KM</th><th {tdR}>Kokku</th><th {td}></th></tr>");
        foreach (var d in rows)
        {
            var x = d.Extraction!.Data;
            sb.Append($"<tr><td {td}>{E(x.InvoiceDate)}</td><td {td}>{E(x.SupplierName)}</td><td {td}>{E(x.InvoiceNumber)}</td>" +
                      $"<td {tdR}>{Money(x.NetAmount)}</td><td {tdR}>{Money(x.VatAmount)}</td><td {tdR}><b>{Money(x.TotalAmount)}</b></td><td {td}>{E(x.Currency)}</td></tr>");
        }
        foreach (var t in Totals(rows))
            sb.Append($"<tr><td {td} colspan=\"3\"><b>Kokku</b></td><td {tdR}>{Money(t.Net)}</td><td {tdR}>{Money(t.Vat)}</td><td {tdR}><b>{Money(t.Total)}</b></td><td {td}>{E(t.Currency)}</td></tr>");
        sb.Append("</table>");
        if (vat.Count > 0)
        {
            sb.Append("<p><b>Käibemaks</b></p>");
            sb.Append("<table style=\"border-collapse:collapse;font-family:Arial,sans-serif;font-size:14px\">");
            sb.Append($"<tr><th {td}>Käsitlus (soovitus)</th><th {tdR}>Arveid</th><th {tdR}>Ilma KM-ta</th><th {tdR}>Sisendkäibemaks</th><th {tdR}>Pöördmaksustatav KM</th><th {td}></th></tr>");
            foreach (var v in vat)
                sb.Append($"<tr><td {td}>{E(VatClassifier.Label(v.Treatment))}</td><td {tdR}>{v.Count}</td><td {tdR}>{Money(v.Net)}</td>" +
                          $"<td {tdR}>{Money(v.InputVat)}</td><td {tdR}>{Money(v.ReverseChargeVat)}</td><td {td}>{E(v.Currency)}</td></tr>");
            sb.Append("</table>");
            sb.Append($"<p style=\"color:#666\">{E(VatDisclaimer)}</p>");
        }
        sb.Append("<p>Lugupidamisega</p>");
        return sb.ToString();
    }

    static string Money(decimal? amount) => amount?.ToString("N2", Estonian) ?? "–";

    /// <summary>„2026-11-05 Tarnija Näide AS 2026-118.pdf“ – raamatupidajal on lihtne sorteerida.</summary>
    static string UniqueFileName(ProcessedDocument doc, HashSet<string> used)
    {
        var x = doc.Extraction!.Data;
        var parts = new[] { x.InvoiceDate, x.SupplierName, x.InvoiceNumber }.Where(p => !string.IsNullOrWhiteSpace(p));
        var baseName = string.Join(" ", parts);
        if (baseName.Length == 0)
            baseName = Path.GetFileNameWithoutExtension(doc.Source.FileName);

        var safe = new string(baseName.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '/' ? '-' : c).ToArray()).Trim();
        var name = safe + ".pdf";
        for (var i = 2; !used.Add(name); i++)
            name = $"{safe} ({i}).pdf";
        return name;
    }
}
