using EmailTriage.Evals;

namespace EmailTriage.Tests;

public class EvalTests
{
    static EvalCase Case(string id, EmailCategory category, Priority priority) => new()
    {
        Id = id,
        From = "x@y.ee",
        Subject = id,
        Body = id,
        Received = DateTimeOffset.Parse("2026-12-15T09:00:00+02:00"),
        ExpectedCategory = category,
        ExpectedPriority = priority,
    };

    [Fact]
    public void Dataset_is_valid_and_covers_every_category()
    {
        var cases = EvalDataset.Load(Path.Combine(AppContext.BaseDirectory, "evals", "dataset.json"));

        Assert.True(cases.Count >= 15);
        Assert.All(cases, c => Assert.False(string.IsNullOrWhiteSpace(c.Note)));
        foreach (var category in Enum.GetValues<EmailCategory>())
            Assert.Contains(cases, c => c.ExpectedCategory == category);
    }

    [Fact]
    public async Task Runner_keeps_order_and_turns_exceptions_into_errors()
    {
        var cases = new[]
        {
            Case("a", EmailCategory.Invoice, Priority.Normal),
            Case("boom", EmailCategory.Spam, Priority.Low),
            Case("c", EmailCategory.Other, Priority.Normal),
        };
        var classifier = new FakeClassifier(email =>
            email.Subject == "boom"
                ? throw new TriageException("mudel keeldus")
                : FakeClassifier.Result(EmailCategory.Invoice, Priority.Normal));

        var results = await EvalRunner.RunAsync(classifier, cases, maxParallel: 2);

        Assert.Equal(new[] { "a", "boom", "c" }, results.Select(r => r.Case.Id));
        Assert.Equal("mudel keeldus", results[1].Error);
        Assert.Null(results[1].Outcome);
    }

    [Fact]
    public async Task Scorer_counts_errors_as_wrong_and_computes_precision_recall()
    {
        var cases = new[]
        {
            Case("inv-ok", EmailCategory.Invoice, Priority.High),
            Case("inv-as-spam", EmailCategory.Invoice, Priority.High),
            Case("spam-ok", EmailCategory.Spam, Priority.Low),
            Case("error", EmailCategory.Spam, Priority.Low),
        };
        var classifier = new FakeClassifier(email => email.Subject switch
        {
            "inv-ok" => FakeClassifier.Result(EmailCategory.Invoice, Priority.High),
            "inv-as-spam" => FakeClassifier.Result(EmailCategory.Spam, Priority.High),
            "spam-ok" => FakeClassifier.Result(EmailCategory.Spam, Priority.Normal),
            _ => throw new TriageException("viga"),
        });

        var report = EvalScorer.Score(await EvalRunner.RunAsync(classifier, cases));

        Assert.Equal(4, report.Total);
        Assert.Equal(1, report.Errors);
        Assert.Equal(0.5, report.CategoryAccuracy);   // inv-ok, spam-ok
        Assert.Equal(0.5, report.PriorityAccuracy);   // inv-ok, inv-as-spam
        Assert.Equal(new TokenUsage(300, 60), report.Usage);
        Assert.Equal(3, report.Mistakes.Count);

        var spam = report.PerCategory[EmailCategory.Spam];
        Assert.Equal(2, spam.Expected);
        Assert.Equal(2, spam.Predicted);   // inv-as-spam + spam-ok
        Assert.Equal(0.5, spam.Precision);
        Assert.Equal(0.5, spam.Recall);
    }

    [Fact]
    public void Pricing_estimates_haiku_cost()
    {
        var cost = Pricing.EstimateUsd("claude-haiku-5-5", new TokenUsage(1_000_000, 1_000_000));

        Assert.Equal(0.60m, cost);
        Assert.Null(Pricing.EstimateUsd("tundmatu-mudel", new TokenUsage(1, 1)));
    }

    [Fact]
    public void Cache_reads_are_much_cheaper_than_normal_input()
    {
        // Sama 1M sisendtokenit: tavahinnaga vs vahemälust
        var normal = Pricing.EstimateUsd("claude-haiku-5-5", new TokenUsage(1_000_000, 0));
        var cached = Pricing.EstimateUsd("claude-haiku-5-5", new TokenUsage(0, 0, CacheReadTokens: 1_000_000));

        Assert.Equal(0.10m, normal);
        Assert.Equal(0.01m, cached);
    }

    [Fact]
    public void Usage_sums_cache_tokens()
    {
        var total = new TokenUsage(10, 5, 100, 0) + new TokenUsage(10, 5, 0, 100);

        Assert.Equal(new TokenUsage(20, 10, 100, 100), total);
        Assert.Equal(220, total.TotalInputTokens);
    }
}

public class StabilityTests
{
    static EvalCase Case(string id) => new()
    {
        Id = id, From = "x@y.ee", Subject = id, Body = id,
        Received = DateTimeOffset.Parse("2026-12-15T09:00:00+02:00"),
        ExpectedCategory = EmailCategory.Invoice, ExpectedPriority = Priority.High,
    };

    [Fact]
    public async Task Finds_cases_where_the_model_answers_differently_between_runs()
    {
        var cases = new[] { Case("stabiilne"), Case("kõikuv") };
        var call = 0;
        // "kõikuv" vastab vaheldumisi invoice ja spam
        var classifier = new FakeClassifier(email => email.Subject == "kõikuv" && call++ % 2 == 1
            ? FakeClassifier.Result(EmailCategory.Spam, Priority.Low)
            : FakeClassifier.Result(EmailCategory.Invoice, Priority.High));

        var runs = new List<IReadOnlyList<EmailTriage.Evals.EvalResult>>();
        for (var i = 0; i < 4; i++)
            runs.Add(await EmailTriage.Evals.EvalRunner.RunAsync(classifier, cases, maxParallel: 1));

        var stability = EmailTriage.Evals.StabilityAnalyzer.Analyze(runs);

        Assert.True(stability[0].IsStable);
        Assert.Equal(4, stability[0].CorrectRuns);

        Assert.False(stability[1].IsStable);
        Assert.Equal(2, stability[1].Variants.Count);
        Assert.Equal(2, stability[1].CorrectRuns);
    }
}
