namespace EmailTriage.Tests;

/// <summary>
/// Testides kasutatav „mudel“: vastab etteantud funktsiooni järgi, ilma API-ta ja kuludeta.
/// Nii saab töövoo loogikat testida deterministlikult.
/// </summary>
public sealed class FakeClassifier(Func<Email, TriageResult> respond) : IEmailClassifier
{
    public int Calls { get; private set; }

    public Task<ClassificationOutcome> ClassifyAsync(Email email, CancellationToken cancellationToken = default)
    {
        Calls++;
        var result = respond(email);
        return Task.FromResult(new ClassificationOutcome(result, new TokenUsage(100, 20), TimeSpan.FromMilliseconds(5), "fake"));
    }

    public static TriageResult Result(EmailCategory category, Priority priority) =>
        new() { Category = category, Priority = priority, Reasoning = "test", Summary = "test", Language = "et", Confidence = 0.9 };
}
