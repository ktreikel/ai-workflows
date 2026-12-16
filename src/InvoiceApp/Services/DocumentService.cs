using System.Security.Cryptography;
using System.Text.Json;
using InvoiceApp.Data;
using InvoiceCollector.EInvoice;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Services;

public sealed record UploadResult(Document Document, bool Duplicate);

public sealed record MonthInfo(string Key, int Total, int NeedsAttention);

/// <summary>
/// Dokumentide äriloogika. IGA meetod võtab organizationId ja filtreerib selle järgi –
/// see on SaaS-i kõige tähtsam reegel. Kasutab DbContext-tehast, sest Blazor Serveri
/// ühendus elab kaua ja üks DbContext ei tohi nii kaua elada.
/// </summary>
public sealed class DocumentService(IDbContextFactory<AppDbContext> dbFactory, IFileStore files, ExtractionQueue queue, TimeProvider clock, IExchangeRates rates)
{
    public const long MaxFileBytes = 10 * 1024 * 1024;

    public async Task<UploadResult> UploadAsync(
        Guid organizationId, string fileName, byte[] data, DocumentSource source,
        DateTimeOffset? receivedAt = null, string? gmailMessageId = null, CancellationToken ct = default)
    {
        if (data.Length == 0 || data.Length > MaxFileBytes)
            throw new InvalidOperationException($"Fail peab olema 1 B – {MaxFileBytes / 1024 / 1024} MB.");
        var isXml = EInvoiceReader.LooksLikeXml(data);
        if (!IsPdf(data) && !isXml)
            throw new InvalidOperationException("See ei ole PDF-fail ega e-arve (XML).");

        var hash = Hash(data);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var existing = await db.Documents.FirstOrDefaultAsync(d => d.OrganizationId == organizationId && d.Sha256 == hash, ct);
        if (existing is not null)
            return new UploadResult(existing, Duplicate: true);

        // PostgreSQL timestamptz võtab vastu ainult UTC – teisendame siin, mitte iga kutsuja juures.
        var received = (receivedAt ?? clock.GetUtcNow()).ToUniversalTime();
        var doc = new Document
        {
            OrganizationId = organizationId,
            FileName = Path.GetFileName(fileName),
            Sha256 = hash,
            SizeBytes = data.Length,
            StoragePath = "",
            Source = source,
            GmailMessageId = gmailMessageId,
            ReceivedAt = received,
            UploadedAt = clock.GetUtcNow(),
            AccountingDate = Period.ToTallinnDate(received),
            Status = DocumentStatus.Processing,
            StatusReason = "ootab lugemist",
        };
        doc.StoragePath = await files.SaveAsync(organizationId, doc.Id, data, isXml ? ".xml" : ".pdf", ct);

        db.Documents.Add(doc);
        await db.SaveChangesAsync(ct);

        await queue.EnqueueAsync(doc.Id, ct);
        return new UploadResult(doc, Duplicate: false);
    }

    /// <summary>Millised failid (SHA-256 järgi) on juba olemas – impordi eelvaates „juba imporditud“.</summary>
    public async Task<HashSet<string>> ExistingHashesAsync(Guid organizationId, IEnumerable<string> hashes, CancellationToken ct = default)
    {
        var list = hashes.Distinct().ToList();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var found = await db.Documents.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId && list.Contains(d.Sha256))
            .Select(d => d.Sha256)
            .ToListAsync(ct);
        return found.ToHashSet();
    }

    public static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public async Task<Document?> GetAsync(Guid organizationId, Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.OrganizationId == organizationId && d.Id == id, ct);
    }

    public static string ContentType(Document doc) =>
        doc.StoragePath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ? "application/xml" : "application/pdf";

    public async Task<byte[]?> ReadPdfAsync(Guid organizationId, Guid id, CancellationToken ct = default)
    {
        var doc = await GetAsync(organizationId, id, ct);
        return doc is null ? null : await files.ReadAsync(doc.StoragePath, ct);
    }

    public async Task<IReadOnlyList<Document>> ListAsync(Guid organizationId, Period period, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Documents.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId && d.AccountingDate >= period.From && d.AccountingDate <= period.ToInclusive)
            .OrderBy(d => d.Direction).ThenBy(d => d.AccountingDate).ThenBy(d => d.FileName)
            .ToListAsync(ct);
    }

    /// <summary>Kõik, mis on veel pooleli (lugemisel või vajab otsust) – üle kõigi kuude.</summary>
    public async Task<IReadOnlyList<Document>> ListOpenAsync(Guid organizationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Documents.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId &&
                        (d.Status == DocumentStatus.Processing || d.Status == DocumentStatus.NeedsReview || d.Status == DocumentStatus.Failed))
            .OrderByDescending(d => d.UploadedAt)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<MonthInfo>> MonthsAsync(Guid organizationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.Documents.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId)
            .Select(d => new { d.AccountingDate, d.Status })
            .ToListAsync(ct);

        return rows
            .GroupBy(r => new DateOnly(r.AccountingDate.Year, r.AccountingDate.Month, 1))
            .OrderByDescending(g => g.Key)
            .Select(g => new MonthInfo(g.Key.ToString("yyyy-MM"), g.Count(),
                g.Count(r => r.Status is DocumentStatus.NeedsReview or DocumentStatus.Failed or DocumentStatus.Processing)))
            .ToList();
    }

    /// <summary>Inimese parandused. Raamatupidamise kuupäev arvutatakse uuesti (arve kuupäev võis muutuda).</summary>
    /// <param name="accountingMonth">
    /// Mis kuu käibedeklaratsiooni arve läheb. null = arve kuupäeva kuu (tavaline).
    /// Muu kuu: nt eelmise kuu arve tuli pärast selle kuu KMD esitamist → sisendkäibemaks arvatakse maha
    /// arve saamise kuul (KMS § 31 lg 9).
    /// </param>
    /// <param name="lines">Arve read (mitu KM määra või kulukontot). null = jäta senised; tühi = ridu pole.</param>
    /// <param name="purchaseArticleId">Selle arve kulukonto e-arveldajas; null = tarnija vaikimisi.</param>
    public async Task<Document?> SaveAsync(Guid organizationId, Guid id, InvoiceData data, InvoiceDirection direction,
        DateOnly? accountingMonth = null, IReadOnlyList<DocumentLine>? lines = null, int? purchaseArticleId = null, CancellationToken ct = default)
    {
        if (lines is { Count: > 0 } && LinesProblem(data, lines) is { } problem)
            throw new InvalidOperationException(problem);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.OrganizationId == organizationId && d.Id == id, ct);
        if (doc is null)
            return null;

        doc.Data.CopyFrom(data);
        doc.Direction = direction;
        doc.PurchaseArticleId = purchaseArticleId;
        if (lines is not null)
        {
            doc.Lines.Clear();
            doc.Lines.AddRange(lines.Select((l, i) => new DocumentLine
            {
                Position = i,
                Description = string.IsNullOrWhiteSpace(l.Description) ? null : l.Description.Trim() is var t && t.Length > 200 ? t[..200] : l.Description.Trim(),
                Net = l.Net, VatRate = l.VatRate, Vat = l.Vat, PurchaseArticleId = l.PurchaseArticleId,
            }));
        }
        await DocumentProcessor.SetRateAsync(doc, rates, ct);
        var natural = TaxPointOf(doc, data, direction).Date;
        doc.AccountingDate = accountingMonth is { } m && !TaxPoint.SameMonth(m, natural)
            ? new DateOnly(m.Year, m.Month, 1)
            : natural;
        await db.SaveChangesAsync(ct);
        return doc;
    }

    /// <summary>KMD kuupäev reegli järgi (käibe kuupäev, arve kuupäev, hilja saabunud ostuarve).</summary>
    public static TaxPointResult TaxPointOf(Document doc, InvoiceData data, InvoiceDirection direction) =>
        TaxPoint.For(direction == InvoiceDirection.Purchase, data.InvoiceDate, data.SupplyDate,
            Period.ToTallinnDate(doc.ReceivedAt), doc.Source is DocumentSource.Gmail or DocumentSource.Outlook);

    public static readonly decimal[] VatRates = [24m, 22m, 13m, 9m, 5m];

    /// <summary>Miks read ei sobi (null = sobivad): summad peavad klappima arvega sendi pealt.</summary>
    public static string? LinesProblem(InvoiceData data, IReadOnlyList<DocumentLine> lines)
    {
        if (lines.Count > 30)
            return "Ridu saab olla kuni 30.";
        if (lines.FirstOrDefault(l => l.VatRate is { } r && !VatRates.Contains(r)) is { } bad)
            return $"KM määr {bad.VatRate}% pole Eestis kasutusel (24, 22, 13, 9 või 5).";
        var net = lines.Sum(l => l.Net);
        var vat = lines.Sum(l => l.Vat);
        if (net != (data.NetAmount ?? 0) || vat != (data.VatAmount ?? 0))
            return $"Ridade summa {net:N2} + KM {vat:N2} ei klapi arvega ({data.NetAmount ?? 0:N2} + KM {data.VatAmount ?? 0:N2}).";
        return null;
    }

    /// <summary>Proovi uuesti saada kurss arvetele, millel see puudub (nt võrk oli maas).</summary>
    public async Task<int> RefreshRatesAsync(Guid organizationId, Period period, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var docs = await db.Documents
            .Where(d => d.OrganizationId == organizationId && d.AccountingDate >= period.From && d.AccountingDate <= period.ToInclusive
                        && d.Data.Currency != null && d.Data.Currency != "EUR" && d.EurRate == null)
            .ToListAsync(ct);
        foreach (var doc in docs)
            await DocumentProcessor.SetRateAsync(doc, rates, ct);
        await db.SaveChangesAsync(ct);
        return docs.Count(d => d.EurRate is not null);
    }

    public Task<Document?> ConfirmAsync(Guid organizationId, Guid id, CancellationToken ct = default) =>
        SetStatusAsync(organizationId, id, DocumentStatus.Confirmed, "kinnitatud", ct);

    public Task<Document?> RejectAsync(Guid organizationId, Guid id, CancellationToken ct = default) =>
        SetStatusAsync(organizationId, id, DocumentStatus.Rejected, "käsitsi tagasi lükatud", ct);

    public Task<Document?> ReopenAsync(Guid organizationId, Guid id, CancellationToken ct = default) =>
        SetStatusAsync(organizationId, id, DocumentStatus.NeedsReview, "avatud uuesti", ct);

    /// <summary>Loe uuesti (nt pärast prompti parandust). Inimese parandused kirjutatakse üle.</summary>
    public async Task<Document?> ReprocessAsync(Guid organizationId, Guid id, CancellationToken ct = default)
    {
        var doc = await SetStatusAsync(organizationId, id, DocumentStatus.Processing, "ootab uuesti lugemist", ct);
        if (doc is not null)
            await queue.EnqueueAsync(doc.Id, ct);
        return doc;
    }

    public async Task<bool> DeleteAsync(Guid organizationId, Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.OrganizationId == organizationId && d.Id == id, ct);
        if (doc is null || doc.Status == DocumentStatus.Confirmed)
            return false; // kinnitatud dokumenti ei kustuta – raamatupidamise algdokument
        db.Documents.Remove(doc);
        await db.SaveChangesAsync(ct);
        return true;
    }

    async Task<Document?> SetStatusAsync(Guid organizationId, Guid id, DocumentStatus status, string reason, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.OrganizationId == organizationId && d.Id == id, ct);
        if (doc is null)
            return null;

        doc.Status = status;
        doc.StatusReason = reason;
        doc.ConfirmedAt = status == DocumentStatus.Confirmed ? clock.GetUtcNow() : null;
        await db.SaveChangesAsync(ct);
        return doc;
    }

    static bool IsPdf(byte[] data) => data.Length >= 5 && data[0] == '%' && data[1] == 'P' && data[2] == 'D' && data[3] == 'F' && data[4] == '-';
}

/// <summary>
/// Üks dokument Claude'i kaudu: loe → kood otsustab (ost/müük/kõrvale) → salvesta.
/// Taustatöötaja kutsub seda; testid kutsuvad otse.
/// </summary>
public sealed class DocumentProcessor(IDbContextFactory<AppDbContext> dbFactory, IFileStore files, IExtractorFactory extractors, IExchangeRates rates)
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public async Task ProcessAsync(Guid documentId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (doc is null || doc.Status != DocumentStatus.Processing)
            return;

        var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == doc.OrganizationId, ct);

        try
        {
            // Iga ettevõte oma API võtmega. Kui võti puudub, läheb dokument olekusse Failed
            // selge veaga („lisa see lehel Seaded“) – rakendus ise ei kuku, „Loe uuesti“ proovib hiljem.
            var extractor = extractors.Create(org);
            var data = await files.ReadAsync(doc.StoragePath, ct);
            var attachment = new MailAttachment(doc.GmailMessageId ?? doc.Id.ToString(), "", "", doc.ReceivedAt, doc.FileName, data);

            var outcome = await extractor.ExtractAsync(attachment, ct);
            Apply(doc, outcome, org.ToIdentity());
            await SetRateAsync(doc, rates, ct);
            if (doc.Status != DocumentStatus.Rejected && await FindDuplicateAsync(db, doc, ct) is { } original)
            {
                if (EInvoiceFirstExtractor.IsEInvoice(doc.Model) && !EInvoiceFirstExtractor.IsEInvoice(original.Model)
                    && original.Status != DocumentStatus.Confirmed)
                {
                    // E-arve on täpsem kui AI loetud PDF → jätame e-arve, PDF-i koopia läheb kõrvale.
                    var pdf = await db.Documents.FirstAsync(d => d.Id == original.Id, ct);
                    pdf.Status = DocumentStatus.Rejected;
                    pdf.StatusReason = $"asendatud e-arvega ({doc.FileName})";
                }
                else
                {
                    doc.Status = DocumentStatus.Rejected;
                    doc.StatusReason = $"duplikaat: sama arve on juba olemas ({original.FileName}, {original.AccountingDate:dd.MM.yyyy})";
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            doc.Status = DocumentStatus.Failed;
            doc.StatusReason = Truncate($"lugemine ebaõnnestus: {ex.Message}", 1000);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Sama arve teine koopia (teine kiri, teine failiversioon → teine räsi): sama tarnija + arve number.
    /// Räsi järgi püüab kinni ainult täpselt sama faili; see püüab kinni ka „tellimus vastu võetud“ kirja manuse.
    /// </summary>
    public static async Task<Document?> FindDuplicateAsync(AppDbContext db, Document doc, CancellationToken ct)
    {
        var key = DuplicateKey(doc);
        if (key is null)
            return null;

        var candidates = await db.Documents.AsNoTracking()
            .Where(d => d.OrganizationId == doc.OrganizationId && d.Id != doc.Id
                        && d.Status != DocumentStatus.Rejected && d.Status != DocumentStatus.Processing && d.Data.InvoiceNumber != null)
            .ToListAsync(ct);
        return candidates.Where(d => DuplicateKey(d) == key).OrderBy(d => d.UploadedAt).FirstOrDefault();
    }

    /// <summary>Tarnija + arve number + liik (ost/müük). Sama loogika mis käsurea Deduplicatoril.</summary>
    public static string? DuplicateKey(Document doc) =>
        Deduplicator.Key(doc.Data.ToExtraction()) is { } key ? $"{doc.Direction}|{key}" : null;

    /// <summary>EKP kurss arve kuupäeval (või saabumise päeval), kui arve pole eurodes.</summary>
    public static async Task SetRateAsync(Document doc, IExchangeRates rates, CancellationToken ct)
    {
        doc.EurRate = null;
        doc.EurRateDate = null;
        if (doc.Data.Currency is not { } currency || currency == "EUR")
            return;
        var day = doc.Data.InvoiceDate ?? Period.ToTallinnDate(doc.ReceivedAt);
        if (await rates.GetAsync(currency, day, ct) is { } rate)
        {
            doc.EurRate = rate.Rate;
            doc.EurRateDate = rate.Date;
        }
    }

    /// <summary>Mudeli tulemus + koodi otsus dokumendile. Avalik testide jaoks.</summary>
    public static void Apply(Document doc, ExtractionOutcome outcome, CompanyIdentity company)
    {
        var x = outcome.Data;
        var attachment = new MailAttachment("", "", "", doc.ReceivedAt, doc.FileName, []);

        // Periood = dokumendi enda kuu – rakenduses ei jäeta arvet kuu pärast kõrvale, see lihtsalt läheb oma kuu alla.
        var date = Mapping.ToData(x).InvoiceDate ?? Period.ToTallinnDate(doc.ReceivedAt);
        var decision = InvoiceFilter.Decide(x, attachment, company, Period.Month(date.Year, date.Month));

        doc.Data.CopyFrom(x.ToData());
        doc.Direction = decision.Direction;
        doc.AccountingDate = DocumentService.TaxPointOf(doc, doc.Data, decision.Direction).Date;
        // E-arve mitme KM määraga → read määrade kaupa (inimene saab neile kulukonto valida).
        doc.Lines.Clear();
        doc.Lines.AddRange(x.VatLines.Select((l, i) => new DocumentLine
        {
            Position = i,
            Description = l.Rate is { } r ? $"KM {r:0.##}%" : "KM-ita",
            Net = l.Net, VatRate = l.Rate, Vat = l.Vat,
        }));
        doc.ExtractedJson = JsonSerializer.Serialize(x, Json);
        doc.Model = outcome.Model;
        doc.InputTokens = outcome.Usage.TotalInputTokens;
        doc.OutputTokens = outcome.Usage.OutputTokens;
        doc.Status = decision.Decision == Decision.Skip ? DocumentStatus.Rejected : DocumentStatus.NeedsReview;
        doc.StatusReason = decision.Reason;
    }

    static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
