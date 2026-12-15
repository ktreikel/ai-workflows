namespace AiWorkflows;

/// <summary>
/// Hinnangulise kulu arvutamine tokenitest.
/// ⚠️ Hinnad muutuvad – kontrolli ajakohast hinnakirja:
/// https://platform.claude.com/docs/en/about-claude/pricing
/// Hinnad on USD miljoni tokeni kohta (seis: detsember 2026).
/// </summary>
public static class Pricing
{
    // (sisend, väljund, vahemällu kirjutamine 5 min, vahemälust lugemine) USD / miljon tokenit.
    // Haiku 5.5 kehtib alla 100 000 tokeni pikkuste päringute kohta (meil alati).
    static readonly Dictionary<string, (decimal Input, decimal Output, decimal CacheWrite, decimal CacheRead)> PerMillionTokens = new()
    {
        ["claude-haiku-5-5"] = (0.10m, 0.50m, 0.125m, 0.01m),
        ["claude-sonnet-5-5"] = (2m, 10m, 2.50m, 0.10m),
        ["claude-opus-5-5"] = (4m, 20m, 5m, 0.20m),
    };

    /// <summary>Hinnanguline hind USD-des või null, kui mudeli hinda pole tabelis.</summary>
    public static decimal? EstimateUsd(string model, TokenUsage usage)
    {
        if (!PerMillionTokens.TryGetValue(model, out var p))
            return null;

        return (usage.InputTokens * p.Input
              + usage.OutputTokens * p.Output
              + usage.CacheWriteTokens * p.CacheWrite
              + usage.CacheReadTokens * p.CacheRead) / 1_000_000m;
    }
}
