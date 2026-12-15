namespace EmailTriage.Evals;

/// <summary>Üks vastusevariant, mida mudel sama kirja kohta andis.</summary>
public sealed record AnswerVariant(EmailCategory? Category, Priority? Priority, int Count, string? ExampleReasoning)
{
    public bool IsError => Category is null;
}

/// <summary>
/// Kui järjepidevalt vastab mudel sama kirja kohta mitmel jooksul.
/// Ebastabiilne kiri = prompti reegel on selle juhtumi jaoks ebaselge (mudel „arvab“).
/// </summary>
public sealed record CaseStability(EvalCase Case, int Runs, int CorrectRuns, IReadOnlyList<AnswerVariant> Variants)
{
    public bool IsStable => Variants.Count == 1 && !Variants[0].IsError;
}

public static class StabilityAnalyzer
{
    /// <param name="runs">Sama andmestiku mitu jooksu; iga jooks samas järjekorras (EvalRunner säilitab järjekorra).</param>
    public static IReadOnlyList<CaseStability> Analyze(IReadOnlyList<IReadOnlyList<EvalResult>> runs)
    {
        if (runs.Count == 0)
            throw new ArgumentException("Pole ühtegi jooksu.", nameof(runs));

        var caseCount = runs[0].Count;
        if (runs.Any(r => r.Count != caseCount))
            throw new ArgumentException("Kõigis jooksudes peab olema sama arv kirju.", nameof(runs));

        return Enumerable.Range(0, caseCount).Select(i =>
        {
            var results = runs.Select(run => run[i]).ToList();

            var variants = results
                .GroupBy(r => (r.Outcome?.Result.Category, r.Outcome?.Result.Priority))
                .Select(g => new AnswerVariant(g.Key.Category, g.Key.Priority, g.Count(), g.First().Outcome?.Result.Reasoning ?? g.First().Error))
                .OrderByDescending(v => v.Count)
                .ToList();

            return new CaseStability(
                results[0].Case,
                Runs: results.Count,
                CorrectRuns: results.Count(r => r.CategoryCorrect && r.PriorityCorrect),
                Variants: variants);
        }).ToList();
    }
}
