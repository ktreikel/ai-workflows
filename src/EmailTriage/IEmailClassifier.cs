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

/// <param name="InputTokens">Tavahinnaga sisendtokenid (vahemälust mitte loetud osa).</param>
/// <param name="CacheWriteTokens">Vahemällu kirjutatud tokenid – veidi kallimad kui tavaline sisend.</param>
/// <param name="CacheReadTokens">Vahemälust loetud tokenid – ~10% tavahinnast (Haiku).</param>
public sealed record TokenUsage(long InputTokens, long OutputTokens, long CacheWriteTokens = 0, long CacheReadTokens = 0)
{
    public static TokenUsage Zero { get; } = new(0, 0);

    /// <summary>Kogu sisend, mida mudel luges (tavaline + vahemälu).</summary>
    public long TotalInputTokens => InputTokens + CacheWriteTokens + CacheReadTokens;

    public static TokenUsage operator +(TokenUsage a, TokenUsage b) =>
        new(a.InputTokens + b.InputTokens,
            a.OutputTokens + b.OutputTokens,
            a.CacheWriteTokens + b.CacheWriteTokens,
            a.CacheReadTokens + b.CacheReadTokens);
}

/// <summary>Mudel ei andnud kasutatavat vastust (keeldus, vastus jäi pooleli jne).</summary>
public sealed class TriageException(string message, Exception? inner = null) : Exception(message, inner);
