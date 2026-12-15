using System.Text.Json;
using System.Text.Json.Serialization;

namespace EmailTriage.Evals;

/// <summary>Üks testkiri koos oodatud vastusega.</summary>
public sealed record EvalCase
{
    public required string Id { get; init; }
    public required string From { get; init; }
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public required DateTimeOffset Received { get; init; }
    public required EmailCategory ExpectedCategory { get; init; }
    public required Priority ExpectedPriority { get; init; }

    /// <summary>Miks see juhtum andmestikus on – mida see testib.</summary>
    public string? Note { get; init; }

    public Email ToEmail() => new(From, Subject, Body, Received);
}

public static class EvalDataset
{
    // Sama vorming mis mudeli vastustes: sales_inquiry, high jne.
    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static IReadOnlyList<EvalCase> Load(string path)
    {
        using var stream = File.OpenRead(path);
        var cases = JsonSerializer.Deserialize<List<EvalCase>>(stream, Options)
            ?? throw new InvalidDataException($"Eval-andmestik on tühi: {path}");

        var duplicate = cases.GroupBy(c => c.Id).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new InvalidDataException($"Eval-andmestikus on korduv id: {duplicate.Key}");

        return cases;
    }
}
