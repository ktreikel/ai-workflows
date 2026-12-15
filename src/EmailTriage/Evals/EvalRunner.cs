namespace EmailTriage.Evals;

public static class EvalRunner
{
    /// <summary>
    /// Laseb kõik testkirjad liigitajast läbi. Mitu päringut korraga (maxParallel),
    /// aga mitte liiga palju – API-l on päringute arvu piirang (429 Too Many Requests).
    /// Üks ebaõnnestunud kiri ei katkesta kogu evali.
    /// </summary>
    public static async Task<IReadOnlyList<EvalResult>> RunAsync(
        IEmailClassifier classifier,
        IReadOnlyList<EvalCase> cases,
        int maxParallel = 4,
        Action<EvalResult>? onResult = null,
        CancellationToken cancellationToken = default)
    {
        using var gate = new SemaphoreSlim(maxParallel);

        var tasks = cases.Select(async evalCase =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var outcome = await classifier.ClassifyAsync(evalCase.ToEmail(), cancellationToken);
                var result = new EvalResult(evalCase, outcome, null);
                onResult?.Invoke(result);
                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var result = new EvalResult(evalCase, null, ex.Message);
                onResult?.Invoke(result);
                return result;
            }
            finally
            {
                gate.Release();
            }
        });

        var results = await Task.WhenAll(tasks);
        return results; // Task.WhenAll säilitab sisendi järjekorra
    }
}
