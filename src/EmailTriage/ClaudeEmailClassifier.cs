using System.Diagnostics;
using Anthropic;
using Anthropic.Models.Messages;
using Anthropic.Services;

namespace EmailTriage;

public sealed record ClassifierOptions
{
    /// <summary>
    /// Haiku on mõeldud suure mahuga liigitamiseks ja tuvastamiseks: kiire ja odav.
    /// Võrdle evaliga: --model claude-sonnet-5-5
    /// </summary>
    public string Model { get; init; } = "claude-haiku-5-5";

    /// <summary>Vastuse maksimaalne pikkus tokenites.</summary>
    public int MaxTokens { get; init; } = 2048;

    /// <summary>
    /// Kui palju mudel enne vastamist mõtleb: low, medium, high.
    /// Liigitamiseks piisab sageli „low“-st – odavam ja kiirem. Kontrolli evaliga!
    /// null = mudeli vaikeväärtus.
    /// </summary>
    public string? Effort { get; init; }

    /// <summary>
    /// Pane süsteemiprompt vahemällu (prompt caching). Prompt on iga kirja puhul sama,
    /// seega järgmised päringud loevad selle vahemälust ~10% hinnaga.
    /// Vahemälu kestab 5 minutit viimasest kasutusest.
    /// </summary>
    public bool PromptCaching { get; init; } = true;
}

/// <summary>Liigitab kirja Claude'iga, kasutades struktureeritud väljundit.</summary>
public sealed class ClaudeEmailClassifier(AnthropicClient client, ClassifierOptions options) : IEmailClassifier
{
    public async Task<ClassificationOutcome> ClassifyAsync(Email email, CancellationToken cancellationToken = default)
    {
        var parameters = new MessageCreateParams
        {
            Model = options.Model,
            MaxTokens = options.MaxTokens,
            // API parameeter „system“ = sinu juhised. Listina, et saaks lisada vahemälu märgendi.
            // cache_control tähendab: „päringu algus kuni selle plokini (k.a süsteemiprompt) pane vahemällu“.
            // Kiri ise tuleb pärast märgendit, nii et see võib iga päringuga erineda.
            System = new List<TextBlockParam>
            {
                new()
                {
                    Text = TriagePrompt.SystemPrompt,
                    CacheControl = options.PromptCaching ? new CacheControlEphemeral() : null,
                },
            },
            Messages = [new UserMessageParam { Content = TriagePrompt.FormatEmail(email) }],
            OutputConfig = options.Effort is null ? null : new OutputConfig { Effort = options.Effort },
        };

        var stopwatch = Stopwatch.StartNew();

        // Create<T> lisab päringule JSON-skeemi TriageResult klassist.
        // API garanteerib, et vastus vastab skeemile.
        var response = await client.Messages.Create<TriageResult>(parameters, cancellationToken);

        stopwatch.Stop();

        // Skeem garanteerib kuju, aga mitte seda, et vastus üldse valmis sai.
        // Kontrolli alati, miks mudel lõpetas.
        var stopReason = response.Message.StopReason?.Raw();
        switch (stopReason)
        {
            case "refusal":
                throw new TriageException("Mudel keeldus kirja töötlemast.");
            case "max_tokens":
                throw new TriageException($"Vastus jäi pooleli (MaxTokens = {options.MaxTokens}). Suurenda MaxTokens väärtust.");
        }

        var result =
            response.Content.Select(block => block.Parsed()).OfType<TriageResult>().FirstOrDefault()
            ?? throw new TriageException($"Vastuses polnud struktureeritud tulemust (stop_reason: {stopReason}).");

        var u = response.Message.Usage;
        var usage = new TokenUsage(
            InputTokens: u.InputTokens,
            OutputTokens: u.OutputTokens,
            CacheWriteTokens: u.CacheCreationInputTokens ?? 0,
            CacheReadTokens: u.CacheReadInputTokens ?? 0);
        return new ClassificationOutcome(result, usage, stopwatch.Elapsed, options.Model);
    }
}
