using System.Diagnostics;
using Anthropic;
using Anthropic.Models.Messages;
using Anthropic.Services;

namespace InvoiceCollector;

public interface IInvoiceExtractor
{
    Task<ExtractionOutcome> ExtractAsync(MailAttachment document, CancellationToken cancellationToken = default);
}

public sealed record ExtractorOptions
{
    /// <summary>Haiku on mõeldud andmete tuvastamiseks. Halva skänni puhul võrdle Sonnetiga.</summary>
    public string Model { get; init; } = "claude-haiku-5-5";

    public int MaxTokens { get; init; } = 2048;

    public string? Effort { get; init; }

    public bool PromptCaching { get; init; } = true;
}

/// <summary>Loeb PDF-i Claude'iga. Claude näeb PDF-i nii tekstina kui ka piltidena (tabelid, logod, skännid).</summary>
public sealed class ClaudeInvoiceExtractor(AnthropicClient client, ExtractorOptions options) : IInvoiceExtractor
{
    public async Task<ExtractionOutcome> ExtractAsync(MailAttachment document, CancellationToken cancellationToken = default)
    {
        var parameters = new MessageCreateParams
        {
            Model = options.Model,
            MaxTokens = options.MaxTokens,
            System = new List<TextBlockParam>
            {
                new()
                {
                    Text = InvoicePrompt.SystemPrompt,
                    CacheControl = options.PromptCaching ? new CacheControlEphemeral() : null,
                },
            },
            Messages =
            [
                new UserMessageParam
                {
                    Content = new List<ContentBlockParam>
                    {
                        // PDF ise – base64. Dokument enne teksti: pikemate dokumentide puhul annab see paremaid tulemusi.
                        new DocumentBlockParam
                        {
                            Source = new Base64PdfSource { Data = Convert.ToBase64String(document.Data) },
                            Title = document.FileName,
                        },
                        new TextBlockParam { Text = InvoicePrompt.FormatContext(document) },
                    },
                },
            ],
            OutputConfig = options.Effort is null ? null : new OutputConfig { Effort = options.Effort },
        };

        var stopwatch = Stopwatch.StartNew();
        var response = await client.Messages.Create<InvoiceExtraction>(parameters, cancellationToken);
        stopwatch.Stop();

        switch (response.Message.StopReason?.Raw())
        {
            case "refusal":
                throw new InvoiceExtractionException("Mudel keeldus dokumenti töötlemast.");
            case "max_tokens":
                throw new InvoiceExtractionException($"Vastus jäi pooleli (MaxTokens = {options.MaxTokens}).");
        }

        var data = response.Content.Select(b => b.Parsed()).OfType<InvoiceExtraction>().FirstOrDefault()
            ?? throw new InvoiceExtractionException("Vastuses polnud struktureeritud tulemust.");

        var u = response.Message.Usage;
        var usage = new TokenUsage(u.InputTokens, u.OutputTokens, u.CacheCreationInputTokens ?? 0, u.CacheReadInputTokens ?? 0);
        return new ExtractionOutcome(data, usage, stopwatch.Elapsed, options.Model);
    }
}
