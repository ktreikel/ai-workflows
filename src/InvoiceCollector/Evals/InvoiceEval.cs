using System.Text.Json;
using System.Text.Json.Serialization;

namespace InvoiceCollector.Evals;

/// <summary>Üks näidis-PDF koos oodatud väärtustega. null = välja ei kontrollita.</summary>
public sealed record InvoiceEvalCase
{
    public required string File { get; init; }
    public required string Note { get; init; }
    public required DocumentType DocumentType { get; init; }
    public required Decision Decision { get; init; }
    public string? InvoiceNumber { get; init; }
    public string? InvoiceDate { get; init; }
    public decimal? TotalAmount { get; init; }
    public string? Currency { get; init; }
    public string? BuyerRegCode { get; init; }
    public string? SupplierCountry { get; init; }
    public VatTreatment? VatTreatment { get; init; }
    public InvoiceDirection? Direction { get; init; }
}

public sealed record FieldCheck(string Field, string? Expected, string? Actual)
{
    public bool Ok => string.Equals(Expected, Actual, StringComparison.OrdinalIgnoreCase);
}

public sealed record InvoiceEvalResult(InvoiceEvalCase Case, ExtractionOutcome? Outcome, FilterDecision? Decision, string? Error, IReadOnlyList<FieldCheck> Checks)
{
    public bool AllOk => Error is null && Checks.All(c => c.Ok);
}

public static class InvoiceEval
{
    /// <summary>Eval-dokumendid on novembri omad; kirja saabumise aeg on fikseeritud, et tulemus ei sõltuks tänasest päevast.</summary>
    public static readonly Period EvalPeriod = Period.Month(2026, 11);
    public static readonly DateTimeOffset EvalReceived = new(2026, 11, 20, 10, 0, 0, TimeSpan.FromHours(2));

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static IReadOnlyList<InvoiceEvalCase> Load(string path) =>
        JsonSerializer.Deserialize<List<InvoiceEvalCase>>(File.ReadAllText(path), Options)
        ?? throw new InvalidDataException($"Tühi eval-fail: {path}");

    public static MailAttachment ToAttachment(InvoiceEvalCase c, string directory) =>
        new($"eval-{c.File}", "eval@naide.ee", "Eval", EvalReceived, c.File, File.ReadAllBytes(Path.Combine(directory, c.File)));

    public static InvoiceEvalResult Score(InvoiceEvalCase c, ExtractionOutcome? outcome, FilterDecision? decision, string? error)
    {
        var checks = new List<FieldCheck>
        {
            new("documentType", Wire(c.DocumentType), outcome is null ? null : Wire(outcome.Data.DocumentType)),
            new("decision", Wire(c.Decision), decision is null ? null : Wire(decision.Decision)),
        };

        if (outcome is not null)
        {
            var d = outcome.Data;
            if (c.InvoiceNumber is not null) checks.Add(new("invoiceNumber", Norm(c.InvoiceNumber), Norm(d.InvoiceNumber)));
            if (c.InvoiceDate is not null) checks.Add(new("invoiceDate", c.InvoiceDate, d.InvoiceDate));
            if (c.TotalAmount is not null) checks.Add(new("totalAmount", Amount(c.TotalAmount), Amount(d.TotalAmount)));
            if (c.Currency is not null) checks.Add(new("currency", c.Currency, d.Currency));
            if (c.BuyerRegCode is not null) checks.Add(new("buyerRegCode", Digits(c.BuyerRegCode), Digits(d.BuyerRegCode)));
            if (c.SupplierCountry is not null) checks.Add(new("supplierCountry", c.SupplierCountry, VatClassifier.Country(d)));
            // Mudel ei vasta sellele otse – see kontrollib mudeli fakte + koodi reegleid koos.
            var direction = decision?.Direction ?? InvoiceDirection.Purchase;
            if (c.VatTreatment is { } vt) checks.Add(new("vatTreatment", Wire(vt), Wire(VatClassifier.Classify(d, direction).Treatment)));
            if (c.Direction is { } dir) checks.Add(new("direction", Wire(dir), Wire(direction)));
        }

        return new InvoiceEvalResult(c, outcome, decision, error, checks);
    }

    /// <summary>Täpsus välja kaupa üle kõigi tulemuste: välja nimi → (õigeid, kokku).</summary>
    public static IReadOnlyDictionary<string, (int Ok, int Total)> FieldAccuracy(IEnumerable<InvoiceEvalResult> results) =>
        results.SelectMany(r => r.Checks)
            .GroupBy(c => c.Field)
            .ToDictionary(g => g.Key, g => (g.Count(c => c.Ok), g.Count()));

    static string Wire<T>(T value) where T : Enum => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
    static string? Norm(string? s) => s is null ? null : new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    static string? Amount(decimal? a) => a?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
    static string? Digits(string? s) => s is null ? null : new string(s.Where(char.IsDigit).ToArray());
}
