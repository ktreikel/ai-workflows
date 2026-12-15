using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic.Helpers;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace InvoiceCollector;

// ─────────────────────────────────────────────────────────────────────────────
// Teine mudelipakkuja: OpenAI ja KÕIK OpenAI-ühilduvad serverid (Chat Completions API):
// Azure OpenAI, vLLM, Ollama, LiteLLM, mõni tulevane riiklik keelemudel jne.
//
// Sama skeem (InvoiceExtraction), sama prompt, samad reeglid (InvoiceFilter, VatClassifier).
// Mudel on vahetatav osa – seepärast on IInvoiceExtractor liides algusest peale.
//
// Kaks režiimi:
//   SendPdf = true   PDF läheb mudelile failina (OpenAI: näeb ka pilte/skänne)
//   SendPdf = false  PDF-ist võetakse tekst SIIN arvutis (PdfPig) ja saadetakse tekstina –
//                    töötab ka mudelitega, mis PDF-e ei loe (enamik oma serveri mudeleid).
//                    Skännitud PDF-il pole teksti → selge viga.
// ─────────────────────────────────────────────────────────────────────────────

public sealed record OpenAiOptions
{
    public required string Model { get; init; }

    /// <summary>API juur, nt https://api.openai.com/v1 või http://localhost:11434/v1 (Ollama).</summary>
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";

    /// <summary>Mõni kohalik server võtit ei vaja.</summary>
    public string? ApiKey { get; init; }

    public bool SendPdf { get; init; } = true;

    /// <summary>
    /// true: response_format json_schema + strict (OpenAI, vLLM, uuem Ollama).
    /// false: ainult „vasta JSON-iga“ + skeem promptis (vanemad serverid). Vähem kindel.
    /// </summary>
    public bool StrictSchema { get; init; } = true;
}

public sealed class OpenAiCompatibleExtractor(HttpClient http, OpenAiOptions options) : IInvoiceExtractor
{
    const int MaxDocumentChars = 60_000;

    public async Task<ExtractionOutcome> ExtractAsync(MailAttachment document, CancellationToken cancellationToken = default)
    {
        var body = BuildRequest(document, options);
        using var request = new HttpRequestMessage(HttpMethod.Post, options.BaseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);

        var stopwatch = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new InvoiceExtractionException($"Mudeli serverit ei leitud ({options.BaseUrl}): {ex.Message}", ex);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvoiceExtractionException($"Mudel vastas veaga {(int)response.StatusCode}: {Shorten(ErrorMessage(text))}");

            var (data, usage) = ParseResponse(text);
            return new ExtractionOutcome(data, usage, stopwatch.Elapsed, options.Model);
        }
    }

    // ── Päring ───────────────────────────────────────────────────────────────

    public static JsonObject BuildRequest(MailAttachment document, OpenAiOptions options)
    {
        var context = InvoicePrompt.FormatContext(document);
        JsonNode userContent;
        if (options.SendPdf)
        {
            userContent = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "file",
                    ["file"] = new JsonObject
                    {
                        ["filename"] = document.FileName,
                        ["file_data"] = "data:application/pdf;base64," + Convert.ToBase64String(document.Data),
                    },
                },
                new JsonObject { ["type"] = "text", ["text"] = context },
            };
        }
        else
        {
            // Dokumendi tekst XML-sildi sees ja kodeeritult – sama prompt injection'i kaitse nagu 1. etapis.
            var pdfText = ExtractText(document.Data);
            userContent = $"{context}\n\n<document>\n{Escape(pdfText)}\n</document>";
        }

        var system = InvoicePrompt.SystemPrompt;
        JsonObject responseFormat;
        if (options.StrictSchema)
        {
            responseFormat = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "invoice_extraction", ["strict"] = true, ["schema"] = StrictSchema() },
            };
        }
        else
        {
            responseFormat = new JsonObject { ["type"] = "json_object" };
            system += $"\n\nVasta AINULT JSON-objektiga, mis vastab sellele skeemile:\n{StrictSchema().ToJsonString()}";
        }

        return new JsonObject
        {
            ["model"] = options.Model,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = userContent },
            },
            ["response_format"] = responseFormat,
        };
    }

    /// <summary>
    /// Sama skeem, mis Claude'ile, aga OpenAI „strict“ reeglite järgi: KÕIK väljad on kohustuslikud
    /// ja valikuline väli on tüübiga [tüüp, "null"]. „format“ eemaldatakse – kõik serverid seda ei toeta.
    /// </summary>
    public static JsonObject StrictSchema()
    {
        var schema = JsonSerializer.SerializeToNode(StructuredOutput.CreateJsonFormat<InvoiceExtraction>().Schema)!.AsObject();
        MakeStrict(schema);
        return schema;
    }

    static void MakeStrict(JsonObject node)
    {
        node.Remove("format");
        if (node["properties"] is not JsonObject properties)
            return;

        var required = (node["required"] as JsonArray)?.Select(r => r!.GetValue<string>()).ToHashSet() ?? [];
        var allRequired = new JsonArray();
        foreach (var (name, value) in properties)
        {
            allRequired.Add(name);
            if (value is not JsonObject property)
                continue;
            MakeStrict(property);
            if (!required.Contains(name) && property["type"] is JsonValue type)
                property["type"] = new JsonArray(type.GetValue<string>(), "null");
        }
        node["required"] = allRequired;
        node["additionalProperties"] = false;
    }

    // ── Vastus ───────────────────────────────────────────────────────────────

    public static (InvoiceExtraction Data, TokenUsage Usage) ParseResponse(string json)
    {
        JsonNode root;
        try { root = JsonNode.Parse(json)!; }
        catch (JsonException ex) { throw new InvoiceExtractionException("Mudeli vastus ei olnud JSON.", ex); }

        var choice = root["choices"]?[0] ?? throw new InvoiceExtractionException("Mudeli vastuses puudub „choices“.");
        var message = choice["message"];

        if (message?["refusal"]?.GetValue<string>() is { Length: > 0 } refusal)
            throw new InvoiceExtractionException($"Mudel keeldus: {Shorten(refusal)}");
        if (choice["finish_reason"]?.GetValue<string>() == "length")
            throw new InvoiceExtractionException("Vastus jäi pooleli (tokenite piir).");

        var content = message?["content"]?.GetValue<string>() ?? throw new InvoiceExtractionException("Mudel ei tagastanud sisu.");

        InvoiceExtraction data;
        try { data = StructuredOutput.Parse<InvoiceExtraction>(StripCodeFence(content)); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvoiceExtractionException($"Mudeli JSON ei vasta skeemile: {Shorten(ex.Message)}", ex);
        }

        var usage = root["usage"];
        var input = usage?["prompt_tokens"]?.GetValue<long>() ?? 0;
        var cached = usage?["prompt_tokens_details"]?["cached_tokens"]?.GetValue<long>() ?? 0;
        var output = usage?["completion_tokens"]?.GetValue<long>() ?? 0;
        return (data, new TokenUsage(input - cached, output, CacheWriteTokens: 0, CacheReadTokens: cached));
    }

    /// <summary>Mõni mudel paneb JSON-i ```json … ``` plokki, kuigi ei peaks.</summary>
    public static string StripCodeFence(string content)
    {
        var s = content.Trim();
        if (!s.StartsWith("```", StringComparison.Ordinal))
            return s;
        var firstNewline = s.IndexOf('\n');
        var lastFence = s.LastIndexOf("```", StringComparison.Ordinal);
        return firstNewline > 0 && lastFence > firstNewline ? s[(firstNewline + 1)..lastFence].Trim() : s.Trim('`');
    }

    // ── PDF → tekst (kohalikult) ─────────────────────────────────────────────

    public static string ExtractText(byte[] pdf)
    {
        var sb = new StringBuilder();
        try
        {
            using var document = PdfDocument.Open(pdf);
            foreach (var page in document.GetPages())
            {
                sb.AppendLine($"--- lk {page.Number} ---");
                sb.AppendLine(ContentOrderTextExtractor.GetText(page));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvoiceExtractionException($"PDF-i ei õnnestunud lugeda: {ex.Message}", ex);
        }

        var text = sb.ToString();
        if (text.Count(char.IsLetterOrDigit) < 20)
            throw new InvoiceExtractionException(
                "PDF-is pole teksti (tõenäoliselt skänn). See mudel loeb ainult teksti – kasuta Claude'i või OpenAI-d.");
        return text.Length > MaxDocumentChars ? text[..MaxDocumentChars] : text;
    }

    static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    static string ErrorMessage(string body)
    {
        try { return JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>() ?? body; }
        catch (JsonException) { return body; }
    }

    static string Shorten(string s) => s.Length <= 300 ? s : s[..300] + "…";
}
