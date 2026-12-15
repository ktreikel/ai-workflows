namespace EmailTriage;

/// <summary>
/// Liides, mille taga on mudel. Töövoog ja eval sõltuvad ainult sellest,
/// nii et teste saab kirjutada ilma API-võtme ja kuludeta (vt FakeClassifier testides)
/// ning hiljem saab mudeli või teenusepakkuja välja vahetada.
/// </summary>
public interface IEmailClassifier
{
    Task<ClassificationOutcome> ClassifyAsync(Email email, CancellationToken cancellationToken = default);
}

/// <summary>Liigituse tulemus koos sellega, mis see maksis ja kaua võttis.</summary>
public sealed record ClassificationOutcome(TriageResult Result, TokenUsage Usage, TimeSpan Duration, string Model);

/// <summary>Mudel ei andnud kasutatavat vastust (keeldus, vastus jäi pooleli jne).</summary>
public sealed class TriageException(string message, Exception? inner = null) : Exception(message, inner);
