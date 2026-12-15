using InvoiceApp.Data;
using MimeKit;

namespace InvoiceApp.Services;

/// <summary>
/// Kuu arved raamatupidajale: sama kiri, mis käsureal (DraftComposer) – kokkuvõte, käibemaks eurodes,
/// CSV ja arved manustena. Kiri tehakse ALATI mustandiks: Gmaili, Outlooki või .eml-failina.
/// Saatmise otsustab inimene.
/// </summary>
public sealed class MonthMail(DocumentService documents, IFileStore files, OrganizationSettings settings)
{
    /// <summary>null, kui kuus pole ühtegi kinnitatud arvet.</summary>
    public async Task<MimeMessage?> BuildAsync(Guid organizationId, Period period, string to, string? from = null, CancellationToken ct = default)
    {
        var org = await settings.GetAsync(organizationId, ct) ?? throw new InvalidOperationException("Ettevõtet ei leitud.");
        var report = MonthReport.Build(period, await documents.ListAsync(organizationId, period, ct));
        if (report.Rows.Count == 0)
            return null;

        var processed = new List<ProcessedDocument>();
        var vatByDoc = new Dictionary<ProcessedDocument, (InvoiceExtraction, VatLine)>();
        foreach (var (doc, vat) in report.Rows)
        {
            var data = await files.ReadAsync(doc.StoragePath, ct);
            var item = new ProcessedDocument(
                new MailAttachment(doc.Id.ToString(), "", "", doc.ReceivedAt, doc.FileName, data),
                new ExtractionOutcome(doc.Data.ToExtraction(), TokenUsage.Zero, TimeSpan.Zero, doc.Model ?? ""),
                FilterDecision.Include("kinnitatud") with { Direction = doc.Direction });
            processed.Add(item);
            vatByDoc[item] = (doc.EurData(), vat);
        }

        return DraftComposer.Compose(processed, period, org.ToIdentity(), to, from, d => vatByDoc[d]);
    }

    /// <summary>.eml-fail, mille Outlook / Windowsi Mail avab MUSTANDINA (päis X-Unsent: 1).</summary>
    public static byte[] ToEml(MimeMessage message)
    {
        message.Headers.Add("X-Unsent", "1");
        using var buffer = new MemoryStream();
        message.WriteTo(buffer);
        return buffer.ToArray();
    }
}
