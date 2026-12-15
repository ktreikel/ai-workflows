using System.Text.Json;
using Anthropic.Helpers;

namespace InvoiceCollector.Tests;

/// <summary>
/// Struktureeritud väljundi skeem kompileeritakse API poolel grammatikaks. Iga valikuline
/// (nullable) väli teeb selle keerukamaks ja liiga keeruline skeem annab
/// „400 Schema is too complex“ – iga päring kukub, mitte ainult mõni.
/// 16 valikulise väljaga juhtus just see; 12-ga töötab.
/// </summary>
public class SchemaBudgetTests
{
    const int MaxOptionalFields = 12;

    [Fact]
    public void Extraction_schema_stays_within_optional_field_budget()
    {
        var schema = JsonSerializer.SerializeToElement(StructuredOutput.CreateJsonFormat<InvoiceExtraction>().Schema);
        var all = schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
        var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToHashSet();
        var optional = all.Where(name => !required.Contains(name)).ToList();

        Assert.True(optional.Count <= MaxOptionalFields,
            $"{optional.Count} valikulist välja (lubatud {MaxOptionalFields}): {string.Join(", ", optional)}");
        Assert.Contains("documentType", required);
        Assert.Contains("reverseChargeMentioned", required);
        Assert.Contains("notes", required);
    }
}
