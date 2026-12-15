namespace InvoiceCollector;

/// <summary>Meie ettevõte – selle järgi otsustab kood, kas arve on meile.</summary>
/// <remarks>
/// <see cref="Bilderman"/> on autori ettevõte ja eval-dokumentide (evals/invoices) „meie“.
/// Oma ettevõtte jaoks pane nimi ja registrikood faili invoice-collector.json (vt README).
/// </remarks>
public sealed record CompanyIdentity(string Name, string RegCode, string? VatNumber = null)
{
    public static CompanyIdentity Bilderman { get; } = new("Bilderman grupp OÜ", "14827364");
}

/// <summary>PDF-manus koos e-kirjaga, millest see tuli.</summary>
public sealed record MailAttachment(
    string MessageId,
    string From,
    string Subject,
    DateTimeOffset Received,
    string FileName,
    byte[] Data);

/// <summary>Mudeli tuvastus koos kulu ja ajaga.</summary>
public sealed record ExtractionOutcome(InvoiceExtraction Data, TokenUsage Usage, TimeSpan Duration, string Model);

public enum Decision
{
    /// <summary>Lisatakse raamatupidajale saadetavasse kirja.</summary>
    Include,

    /// <summary>Tõenäoliselt meie arve, aga midagi on puudu – inimene peab otsustama.</summary>
    Review,

    /// <summary>Ei ole meie selle perioodi arve.</summary>
    Skip,
}

/// <summary>Ostuarve (meie maksame) või müügiarve (meie esitasime kliendile).</summary>
public enum InvoiceDirection { Purchase, Sale }

public sealed record FilterDecision(Decision Decision, string Reason)
{
    public InvoiceDirection Direction { get; init; } = InvoiceDirection.Purchase;

    public static FilterDecision Include(string reason) => new(Decision.Include, reason);
    public static FilterDecision Review(string reason) => new(Decision.Review, reason);
    public static FilterDecision Skip(string reason) => new(Decision.Skip, reason);
}

/// <summary>Üks töödeldud PDF: kust tuli, mida mudel luges, mida kood otsustas.</summary>
public sealed record ProcessedDocument(MailAttachment Source, ExtractionOutcome? Extraction, FilterDecision Decision, string? Error = null)
{
    public InvoiceDirection Direction => Decision.Direction;
}

public sealed class InvoiceExtractionException(string message, Exception? inner = null) : Exception(message, inner);
