namespace AiWorkflows;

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
