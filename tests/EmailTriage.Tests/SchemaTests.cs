using System.Text.Json;
using Anthropic.Helpers;

namespace EmailTriage.Tests;

/// <summary>
/// Need testid näitavad, MIDA SDK mudelile skeemina saadab.
/// Käivita ja vaata väljundit: dotnet test --logger "console;verbosity=detailed"
/// </summary>
public class SchemaTests
{
    static JsonElement Schema()
    {
        var format = StructuredOutput.CreateJsonFormat<TriageResult>();
        return JsonSerializer.SerializeToElement(format.Schema);
    }

    [Fact]
    public void Categories_are_sent_as_snake_case_enum()
    {
        var category = Schema().GetProperty("properties").GetProperty("category").GetRawText();

        foreach (var value in new[] { "sales_inquiry", "support_request", "invoice", "partnership", "newsletter", "spam", "other" })
            Assert.Contains($"\"{value}\"", category);
    }

    [Fact]
    public void Nullable_properties_are_optional_and_the_rest_required()
    {
        var required = Schema().GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();

        Assert.Contains("category", required);
        Assert.Contains("reasoning", required);
        Assert.DoesNotContain("contactName", required);
        Assert.DoesNotContain("referenceNumber", required);
    }

    [Fact]
    public void Reasoning_comes_first_so_the_model_explains_before_deciding()
    {
        var first = Schema().GetProperty("properties").EnumerateObject().First().Name;

        Assert.Equal("reasoning", first);
    }

    [Fact]
    public void Model_output_json_parses_into_TriageResult()
    {
        const string json = """
            {"reasoning":"Konkreetne hinnapäring.","category":"sales_inquiry","priority":"high",
             "summary":"Soovitakse pakkumist.","language":"et","contactName":"Mari","company":null,
             "referenceNumber":null,"needsHumanReview":false,"confidence":0.92}
            """;

        var result = StructuredOutput.Parse<TriageResult>(json);

        Assert.Equal(EmailCategory.SalesInquiry, result.Category);
        Assert.Equal(Priority.High, result.Priority);
        Assert.Equal("Mari", result.ContactName);
        Assert.Null(result.Company);
    }
}
