namespace EmailTriage;

/// <summary>
/// Hinnangulise kulu arvutamine tokenitest.
/// ⚠️ Hinnad muutuvad – kontrolli ajakohast hinnakirja:
/// https://platform.claude.com/docs/en/about-claude/pricing
/// Hinnad on USD miljoni tokeni kohta (seis: detsember 2026).
/// </summary>
public static class Pricing
{
    static readonly Dictionary<string, (decimal Input, decimal Output)> PerMillionTokens = new()
    {
        // Haiku 5.5 hinnakiri algab sellest tasemest („From“) – tegelik hind võib olla kõrgem.
        ["claude-haiku-5-5"] = (0.10m, 0.50m),
        ["claude-sonnet-5-5"] = (2m, 10m),
        ["claude-opus-5-5"] = (4m, 20m),
    };

    /// <summary>Hinnanguline hind USD-des või null, kui mudeli hinda pole tabelis.</summary>
    public static decimal? EstimateUsd(string model, TokenUsage usage)
    {
        if (!PerMillionTokens.TryGetValue(model, out var price))
            return null;

        return (usage.InputTokens * price.Input + usage.OutputTokens * price.Output) / 1_000_000m;
    }
}
