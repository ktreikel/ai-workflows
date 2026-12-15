using MimeKit;

namespace InvoiceCollector;

public interface IMailSource
{
    /// <summary>Kõik PDF-manused kirjadest, mis saabusid antud päevadel (Eesti aja järgi, kaasa arvatud).</summary>
    IAsyncEnumerable<MailAttachment> GetPdfAttachmentsAsync(DateOnly receivedFrom, DateOnly receivedTo, CancellationToken cancellationToken = default);
}

public interface IDraftWriter
{
    /// <summary>Salvestab kirja mustandina (EI saada). Tagastab mustandi id.</summary>
    Task<string> CreateDraftAsync(MimeMessage message, CancellationToken cancellationToken = default);
}

public sealed record CollectorOptions
{
    public required CompanyIdentity Company { get; init; }
    public required string AccountantEmail { get; init; }
    public string? FromEmail { get; init; }

    /// <summary>
    /// Mitu päeva pärast kuu lõppu otsitakse veel kirju – novembri arve võib tulla 3. detsembril.
    /// Kas arve kuulub perioodi, otsustab arve kuupäev (InvoiceFilter), mitte kirja saabumise aeg.
    /// </summary>
    public int GraceDays { get; init; } = 10;

    public int MaxParallel { get; init; } = 4;
}

public sealed record CollectionResult(
    Period Period,
    IReadOnlyList<ProcessedDocument> Documents,
    MimeMessage? Draft,
    TokenUsage Usage)
{
    public IEnumerable<ProcessedDocument> Included => Documents.Where(d => d.Decision.Decision == Decision.Include);
    public IEnumerable<ProcessedDocument> NeedsReview => Documents.Where(d => d.Decision.Decision == Decision.Review);
    public IEnumerable<ProcessedDocument> Skipped => Documents.Where(d => d.Decision.Decision == Decision.Skip);
}

/// <summary>
/// Kogu töövoog:
///   Gmail (PDF-manused) → Claude (tuvasta andmed) → InvoiceFilter (kood otsustab)
///   → Deduplicator → DraftComposer → Gmaili mustand (inimene saadab ise).
/// </summary>
public sealed class InvoiceCollectorService(IMailSource mail, IInvoiceExtractor extractor, CollectorOptions options)
{
    public async Task<CollectionResult> CollectAsync(Period period, DateOnly today, CancellationToken cancellationToken = default)
    {
        // Otsi kirju perioodi algusest kuni GraceDays päeva pärast lõppu (aga mitte tulevikust).
        var searchTo = Min(period.ToInclusive.AddDays(options.GraceDays), today);

        var attachments = new List<MailAttachment>();
        await foreach (var a in mail.GetPdfAttachmentsAsync(period.From, searchTo, cancellationToken))
            attachments.Add(a);

        var processed = await ProcessAllAsync(attachments, period, cancellationToken);
        var documents = Deduplicator.RemoveDuplicates(processed);

        var included = documents.Where(d => d.Decision.Decision == Decision.Include).ToList();
        var draft = included.Count == 0
            ? null
            : DraftComposer.Compose(included, period, options.Company, options.AccountantEmail, options.FromEmail);

        var usage = documents
            .Where(d => d.Extraction is not null)
            .Aggregate(TokenUsage.Zero, (sum, d) => sum + d.Extraction!.Usage);

        return new CollectionResult(period, documents, draft, usage);
    }

    async Task<IReadOnlyList<ProcessedDocument>> ProcessAllAsync(IReadOnlyList<MailAttachment> attachments, Period period, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(options.MaxParallel);

        // Esimene üksi – soojendab prompti vahemälu (vt 1. etapp, prompt caching).
        var first = attachments.Count > 0 ? await ProcessOne(attachments[0]) : null;
        var rest = await Task.WhenAll(attachments.Skip(1).Select(ProcessOne));
        if (first is null)
            return rest;
        return [first, .. rest];

        async Task<ProcessedDocument> ProcessOne(MailAttachment attachment)
        {
            await gate.WaitAsync(ct);
            try
            {
                var outcome = await extractor.ExtractAsync(attachment, ct);
                var decision = InvoiceFilter.Decide(outcome.Data, attachment, options.Company, period);
                return new ProcessedDocument(attachment, outcome, decision);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Üks halb PDF ei peata kogu kuud. See läheb inimesele ülevaatamiseks.
                return new ProcessedDocument(attachment, null, FilterDecision.Review("dokumenti ei õnnestunud lugeda"), ex.Message);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}
