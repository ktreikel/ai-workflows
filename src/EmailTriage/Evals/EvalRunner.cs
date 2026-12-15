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

        // Vahemälu soojendus: esimene kiri üksi. Vahemälu on kasutatav alles siis, kui esimene
        // vastus on alanud – kui kohe 4 päringut korraga saata, kirjutavad kõik neli vahemällu.
        var first = cases.Count > 0 ? await RunOne(cases[0]) : null;

        var tasks = cases.Skip(1).Select(RunOne);
        var rest = await Task.WhenAll(tasks);

        if (first is null)
            return rest;
        return [first, .. rest]; // järjekord säilib

        async Task<EvalResult> RunOne(EvalCase evalCase)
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
        }
    }
}
