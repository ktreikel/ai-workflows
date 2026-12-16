using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Helpers;
using Anthropic.Models.Messages;
using Anthropic.Services;

namespace InvoiceCollector.Ai;

/// <summary>
/// Küsi mudelilt vastus etteantud skeemis (C# klass). Sama liides Claude'ile, OpenAI-le ja
/// OpenAI-ühilduvale oma serverile – nagu arvete lugemisel, on mudel vahetatav osa.
/// Mudel pakub; kood kontrollib vastuse (lubatud väärtused) ja inimene kinnitab.
/// </summary>
public interface IStructuredAi
{
    Task<T> AskAsync<T>(string system, string user, CancellationToken ct = default) where T : class, new();
}

public sealed class ClaudeStructuredAi(AnthropicClient client, string model, int maxTokens = 4096) : IStructuredAi
{
    public async Task<T> AskAsync<T>(string system, string user, CancellationToken ct = default) where T : class, new()
    {
        var parameters = new MessageCreateParams
        {
            Model = model,
            MaxTokens = maxTokens,
            System = new List<TextBlockParam> { new() { Text = system } },
            Messages = [new UserMessageParam { Content = new List<ContentBlockParam> { new TextBlockParam { Text = user } } }],
        };
        var response = await client.Messages.Create<T>(parameters, ct);
        switch (response.Message.StopReason?.Raw())
        {
            case "refusal":
                throw new InvoiceExtractionException("Mudel keeldus vastamast.");
            case "max_tokens":
                throw new InvoiceExtractionException("Vastus jäi pooleli – liiga palju ridu korraga.");
        }
        return response.Content.Select(b => b.Parsed()).OfType<T>().FirstOrDefault()
               ?? throw new InvoiceExtractionException("Mudeli vastuses polnud struktureeritud tulemust.");
    }
}

public sealed class OpenAiStructuredAi(HttpClient http, OpenAiOptions options) : IStructuredAi
{
    public async Task<T> AskAsync<T>(string system, string user, CancellationToken ct = default) where T : class, new()
    {
        var schema = StrictSchemaOf<T>();
        JsonNode responseFormat = options.StrictSchema
            ? new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = typeof(T).Name.ToLowerInvariant(), ["strict"] = true, ["schema"] = schema } }
            : new JsonObject { ["type"] = "json_object" };
        if (!options.StrictSchema)
            system += $"\n\nVasta AINULT JSON-objektiga, mis vastab sellele skeemile:\n{schema.ToJsonString()}";

        var body = new JsonObject
        {
            ["model"] = options.Model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
            ["response_format"] = responseFormat,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, options.BaseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);

        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvoiceExtractionException($"Mudeli server vastas {(int)response.StatusCode}: {(text.Length > 300 ? text[..300] : text)}");

        var content = JsonNode.Parse(text)?["choices"]?[0]?["message"]?["content"]?.GetValue<string>()
                      ?? throw new InvoiceExtractionException("Mudel ei tagastanud sisu.");
        try { return StructuredOutput.Parse<T>(OpenAiCompatibleExtractor.StripCodeFence(content)); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvoiceExtractionException($"Mudeli JSON ei vasta skeemile: {ex.Message}", ex);
        }
    }

    /// <summary>Range skeem (OpenAI strict): kõik väljad nõutud, valikulised nullitavad.</summary>
    public static JsonObject StrictSchemaOf<T>() where T : class, new()
    {
        var schema = JsonSerializer.SerializeToNode(StructuredOutput.CreateJsonFormat<T>().Schema)!.AsObject();
        MakeStrict(schema);
        return schema;
    }

    /// <summary>Käib kogu skeemi läbi (ka massiivide elemendid ja $defs).</summary>
    static void MakeStrict(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray array:
                foreach (var child in array)
                    MakeStrict(child);
                break;
            case JsonObject obj:
                obj.Remove("format");
                if (obj["properties"] is JsonObject properties)
                {
                    var required = (obj["required"] as JsonArray)?.Select(r => r!.GetValue<string>()).ToHashSet() ?? [];
                    var all = new JsonArray();
                    foreach (var (name, value) in properties)
                    {
                        all.Add(name);
                        if (!required.Contains(name) && value is JsonObject p && p["type"] is JsonValue type)
                            p["type"] = new JsonArray(type.GetValue<string>(), "null");
                    }
                    obj["required"] = all;
                    obj["additionalProperties"] = false;
                }
                foreach (var (_, child) in obj.ToList())
                    MakeStrict(child);
                break;
        }
    }
}
