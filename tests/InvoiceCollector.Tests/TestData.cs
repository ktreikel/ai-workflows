using System.Runtime.CompilerServices;

namespace InvoiceCollector.Tests;

static class TestData
{
    public static readonly CompanyIdentity Us = CompanyIdentity.Bilderman;
    public static readonly Period November = Period.Month(2026, 11);

    public static MailAttachment Mail(string file = "arve.pdf", string received = "2026-11-20T10:00:00+02:00", byte[]? data = null) =>
        new($"msg-{file}", "arved@tarnija-naide.ee", "Arve", DateTimeOffset.Parse(received), file, data ?? System.Text.Encoding.UTF8.GetBytes(file));

    public static InvoiceExtraction Invoice(
        DocumentType type = DocumentType.Invoice,
        string? buyerName = "Bilderman grupp OÜ",
        string? buyerRegCode = "14827364",
        string? number = "2026-118",
        string? date = "2026-11-05",
        decimal? total = 1240m,
        string supplier = "Tarnija Näide AS",
        string? currency = "EUR",
        string? supplierCountry = "EE") => new()
    {
        DocumentType = type,
        SupplierName = supplier,
        SupplierCountry = supplierCountry,
        BuyerName = buyerName,
        BuyerRegCode = buyerRegCode,
        InvoiceNumber = number,
        InvoiceDate = date,
        Currency = currency,
        NetAmount = total is null ? null : Math.Round(total.Value / 1.24m, 2),
        VatAmount = total is null ? null : total.Value - Math.Round(total.Value / 1.24m, 2),
        TotalAmount = total,
    };
}

/// <summary>„Mudel“, mis vastab failinime järgi ettemääratud andmetega – testid ilma API-ta.</summary>
sealed class FakeExtractor(Dictionary<string, InvoiceExtraction> byFile) : IInvoiceExtractor
{
    public Task<ExtractionOutcome> ExtractAsync(MailAttachment document, CancellationToken cancellationToken = default) =>
        byFile.TryGetValue(document.FileName, out var data)
            ? Task.FromResult(new ExtractionOutcome(data, new TokenUsage(1000, 100), TimeSpan.FromMilliseconds(5), "fake"))
            : throw new InvoiceExtractionException($"loetamatu: {document.FileName}");
}

sealed class FakeMailSource(params MailAttachment[] attachments) : IMailSource
{
    public (DateOnly From, DateOnly To)? LastQuery { get; private set; }

    public async IAsyncEnumerable<MailAttachment> GetPdfAttachmentsAsync(
        DateOnly receivedFrom, DateOnly receivedTo, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        LastQuery = (receivedFrom, receivedTo);
        foreach (var a in attachments)
        {
            await Task.Yield();
            yield return a;
        }
    }
}
