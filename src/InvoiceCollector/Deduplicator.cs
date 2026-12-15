namespace InvoiceCollector;

/// <summary>
/// Sama arve võib postkasti jõuda mitu korda (edasisaadetud kiri, korduv saatmine,
/// arve + sama PDF meeldetuletuse manusena). Raamatupidaja ei tohi saada seda kaks korda.
/// </summary>
public static class Deduplicator
{
    /// <summary>Jätab igast arvest alles esimese; ülejäänud muudetakse Skip-otsuseks.</summary>
    public static IReadOnlyList<ProcessedDocument> RemoveDuplicates(IReadOnlyList<ProcessedDocument> documents)
    {
        var seenKeys = new HashSet<string>();
        var seenFiles = new HashSet<string>();
        var result = new List<ProcessedDocument>(documents.Count);

        foreach (var doc in documents.OrderBy(d => d.Source.Received))
        {
            if (doc.Decision.Decision == Decision.Skip)
            {
                result.Add(doc);
                continue;
            }

            // Täpselt sama fail (sama sisu) – duplikaat ka siis, kui mudel ei leidnud arve numbrit.
            var fileHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(doc.Source.Data));
            var key = doc.Extraction is null ? null : Key(doc.Extraction.Data);

            if (!seenFiles.Add(fileHash) || (key is not null && !seenKeys.Add(key)))
            {
                result.Add(doc with { Decision = FilterDecision.Skip("duplikaat – sama arve on juba lisatud") });
                continue;
            }

            result.Add(doc);
        }

        return result;
    }

    /// <summary>Tarnija + arve number. Kui numbrit pole, ei saa sisu järgi kindlalt öelda – null.</summary>
    public static string? Key(InvoiceExtraction data)
    {
        if (string.IsNullOrWhiteSpace(data.InvoiceNumber))
            return null;

        var supplier = !string.IsNullOrWhiteSpace(data.SupplierRegCode)
            ? new string(data.SupplierRegCode.Where(char.IsDigit).ToArray())
            : InvoiceFilter.NormalizeName(data.SupplierName ?? "");

        var number = new string(data.InvoiceNumber.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return $"{supplier}|{number}";
    }
}
