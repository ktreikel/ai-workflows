namespace EmailTriage.Evals;

/// <summary>Ühe testkirja tulemus: mida oodati, mida mudel vastas.</summary>
public sealed record EvalResult(EvalCase Case, ClassificationOutcome? Outcome, string? Error)
{
    public bool CategoryCorrect => Outcome?.Result.Category == Case.ExpectedCategory;
    public bool PriorityCorrect => Outcome?.Result.Priority == Case.ExpectedPriority;
}

public sealed record EvalReport(
    int Total,
    int Errors,
    double CategoryAccuracy,
    double PriorityAccuracy,
    TokenUsage Usage,
    TimeSpan AverageDuration,
    IReadOnlyList<EvalResult> Mistakes,
    IReadOnlyDictionary<EmailCategory, CategoryStats> PerCategory);

/// <summary>
/// Precision: kui mudel ütles „X“, kui sageli oli see õige.
/// Recall: kõigist tegelikest „X“-idest, mitu mudel üles leidis.
/// </summary>
public sealed record CategoryStats(int Expected, int Predicted, int Correct)
{
    public double Precision => Predicted == 0 ? 0 : (double)Correct / Predicted;
    public double Recall => Expected == 0 ? 0 : (double)Correct / Expected;
}

public static class EvalScorer
{
    public static EvalReport Score(IReadOnlyList<EvalResult> results)
    {
        if (results.Count == 0)
            throw new ArgumentException("Pole ühtegi tulemust.", nameof(results));

        var answered = results.Where(r => r.Outcome is not null).ToList();

        var perCategory = Enum.GetValues<EmailCategory>().ToDictionary(
            category => category,
            category => new CategoryStats(
                Expected: results.Count(r => r.Case.ExpectedCategory == category),
                Predicted: answered.Count(r => r.Outcome!.Result.Category == category),
                Correct: answered.Count(r => r.CategoryCorrect && r.Case.ExpectedCategory == category)));

        return new EvalReport(
            Total: results.Count,
            Errors: results.Count - answered.Count,
            // Viga (vastust pole) loetakse valeks – nii ei näe eval parem välja, kui on.
            CategoryAccuracy: (double)results.Count(r => r.CategoryCorrect) / results.Count,
            PriorityAccuracy: (double)results.Count(r => r.PriorityCorrect) / results.Count,
            Usage: answered.Aggregate(TokenUsage.Zero, (sum, r) => sum + r.Outcome!.Usage),
            AverageDuration: answered.Count == 0
                ? TimeSpan.Zero
                : TimeSpan.FromMilliseconds(answered.Average(r => r.Outcome!.Duration.TotalMilliseconds)),
            Mistakes: results.Where(r => !r.CategoryCorrect || !r.PriorityCorrect).ToList(),
            PerCategory: perCategory);
    }
}
