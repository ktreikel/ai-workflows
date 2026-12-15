using InvoiceApp.Data;

namespace InvoiceApp.Services;

/// <summary>
/// Kuu kokkuvõte KINNITATUD dokumentidest: käibemaks käsitluse kaupa ja KMD hinnang.
/// Hinnang: müügi KM + pöördmaksustatav KM − sisendkäibemaks. Ainult EUR-summad;
/// muu valuuta tuleb enne eurodeks teisendada (vt NonEurCount).
/// </summary>
public sealed record MonthReport(
    Period Period,
    IReadOnlyList<(Document Document, VatLine Vat)> Rows,
    IReadOnlyList<VatClassifier.SummaryRow> Summary,
    decimal OutputVat,
    decimal ReverseChargeVat,
    decimal InputVat,
    int NonEurCount,
    int AttentionCount,
    int UnconfirmedCount,
    IReadOnlyList<Document> Duplicates)
{
    /// <summary>Positiivne = tasuda Maksuametile, negatiivne = enammakse.</summary>
    public decimal Payable => OutputVat + ReverseChargeVat - InputVat;

    public static MonthReport Build(Period period, IEnumerable<Document> documents)
    {
        var all = documents.ToList();
        var confirmed = all.Where(d => d.Status == DocumentStatus.Confirmed).ToList();
        // Topelt kinnitatud arve (sama tarnija + number) – kokkuvõttesse läheb esimene, ülejäänud on hoiatuses.
        var duplicates = confirmed
            .GroupBy(DocumentProcessor.DuplicateKey)
            .Where(g => g.Key is not null && g.Count() > 1)
            .SelectMany(g => g.OrderBy(d => d.UploadedAt).Skip(1))
            .ToList();
        confirmed = confirmed.Except(duplicates).ToList();
        var rows = confirmed.Select(d => (Document: d, Vat: d.Vat())).ToList();
        var eur = rows.Where(r => r.Vat.Currency == "EUR").ToList();

        return new MonthReport(
            period,
            rows,
            VatClassifier.Summarize(rows.Select(r => (r.Document.Data.ToExtraction(), r.Vat))),
            OutputVat: eur.Sum(r => r.Vat.OutputVat ?? 0),
            ReverseChargeVat: eur.Sum(r => r.Vat.ReverseChargeVat ?? 0),
            InputVat: eur.Sum(r => r.Vat.InputVat ?? 0),
            NonEurCount: rows.Count - eur.Count,
            AttentionCount: rows.Count(r => r.Vat.NeedsAttention),
            UnconfirmedCount: all.Count(d => d.Status is DocumentStatus.NeedsReview or DocumentStatus.Processing or DocumentStatus.Failed),
            Duplicates: duplicates);
    }

    /// <summary>Sama CSV, mis raamatupidaja kirjas (VatCsv) – Exceli jaoks.</summary>
    public byte[] ToCsv() => VatCsv.Build(Rows.Select(r => (r.Document.Direction, r.Document.Data.ToExtraction(), r.Vat, r.Document.FileName)));
}
