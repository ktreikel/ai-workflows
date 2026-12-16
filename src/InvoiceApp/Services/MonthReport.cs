using InvoiceApp.Data;

namespace InvoiceApp.Services;

/// <summary>
/// Kuu arvete seis enne e-arveldajasse saatmist: mis on kinnitamata, topelt, ilma valuutakursita
/// või vajab käibemaksu osas tähelepanu. KMD-d ennast koostab e-arveldaja.
/// </summary>
public sealed record MonthReport(
    Period Period,
    IReadOnlyList<(Document Document, VatLine Vat)> Rows,
    int NonEurCount,
    int AttentionCount,
    int UnconfirmedCount,
    IReadOnlyList<Document> Duplicates)
{
    public static MonthReport Build(Period period, IEnumerable<Document> documents)
    {
        var all = documents.ToList();
        var confirmed = all.Where(d => d.Status == DocumentStatus.Confirmed).ToList();
        // Topelt kinnitatud arve (sama tarnija + number) – esimene jääb, ülejäänud on hoiatuses.
        var duplicates = confirmed
            .GroupBy(DocumentProcessor.DuplicateKey)
            .Where(g => g.Key is not null && g.Count() > 1)
            .SelectMany(g => g.OrderBy(d => d.UploadedAt).Skip(1))
            .ToList();
        var rows = confirmed.Except(duplicates).Select(d => (Document: d, Vat: d.Vat())).ToList();

        return new MonthReport(
            period,
            rows,
            NonEurCount: rows.Count(r => r.Vat.Currency != "EUR"),
            AttentionCount: rows.Count(r => r.Vat.NeedsAttention),
            UnconfirmedCount: all.Count(d => d.Status is DocumentStatus.NeedsReview or DocumentStatus.Processing or DocumentStatus.Failed),
            Duplicates: duplicates);
    }
}
