using System.Globalization;
using System.Text;
using Anthropic.Helpers;
using InvoiceCollector.Ai;
using InvoiceCollector.Bank;

namespace InvoiceCollector.EArveldaja;

public sealed class CostGuess
{
    [SchemaProperty("Tarnija number sisendist (T1 → 1).")]
    public int Supplier { get; set; }

    [SchemaProperty("Lühike põhjendus eesti keeles, kuni 10 sõna.")]
    public string Reason { get; set; } = "";

    [SchemaProperty("Valitud ostuartikli id loendist.")]
    public int ArticleId { get; set; }

    public AiConfidence Confidence { get; set; }
}

public sealed class CostAnswer
{
    public List<CostGuess> Suppliers { get; set; } = [];
}

/// <summary>Tarnija, kellele kulu valitakse (ainult see, mida otsustamiseks vaja).</summary>
public sealed record CostSupplier(string Key, string Name, string? Country, string? Hint, decimal? Total, string? Currency);

public sealed record CostSuggestion(string SupplierKey, int ArticleId, string Reason, bool Certain);

/// <summary>
/// AI pakub igale tarnijale e-arveldaja ostuartikli (kulukonto). Kood lubab ainult loendis olevaid
/// artikleid; inimene kinnitab ja valik jääb tarnija kaupa meelde – järgmine kord AI-d ei vaja.
/// </summary>
public static class CostAiAdvisor
{
    public const int MaxSuppliers = 40;

    public static string SystemPrompt => """
        Oled Eesti mikroettevõtte raamatupidamise abiline. Vali iga tarnija ostuarve jaoks sobivaim ostuartikkel
        (kulukonto) etteantud loendist. Arvesta tarnija nime (nt telekom → side, kütus → auto, tarkvara → IT),
        riigi ja arve kirjeldusega. Kasuta ainult loendis olevaid id-sid. confidence = certain ainult siis,
        kui valik on ilmne. Põhjendus lühike, eesti keeles.
        """;

    public static string UserPrompt(string companyName, IReadOnlyList<CostSupplier> suppliers, IReadOnlyList<EPurchaseArticle> articles)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Ettevõte: {companyName}");
        sb.AppendLine("Ostuartiklid (id: nimi):");
        foreach (var a in articles)
            sb.AppendLine($"{a.Id}: {a.NameEst}");
        sb.AppendLine();
        sb.AppendLine("Tarnijad:");
        for (var i = 0; i < suppliers.Count; i++)
        {
            var s = suppliers[i];
            sb.AppendLine($"T{i + 1}: {s.Name}; riik {s.Country ?? "?"}; arve {s.Total?.ToString("0.00", CultureInfo.InvariantCulture) ?? "?"} {s.Currency}; kirjeldus: {s.Hint ?? "—"}");
        }
        return sb.ToString();
    }

    public static async Task<IReadOnlyList<CostSuggestion>> SuggestAsync(IStructuredAi ai, string companyName,
        IReadOnlyList<CostSupplier> suppliers, IReadOnlyList<EPurchaseArticle> articles, CancellationToken ct = default)
    {
        if (suppliers.Count == 0 || articles.Count == 0)
            return [];
        var result = new List<CostSuggestion>();
        foreach (var batch in suppliers.Chunk(MaxSuppliers))
        {
            var answer = await ai.AskAsync<CostAnswer>(SystemPrompt, UserPrompt(companyName, batch, articles), ct);
            result.AddRange(Validate(answer, batch, articles));
        }
        return result;
    }

    public static IReadOnlyList<CostSuggestion> Validate(CostAnswer answer, IReadOnlyList<CostSupplier> suppliers, IReadOnlyList<EPurchaseArticle> articles)
    {
        var ids = articles.Where(a => a.AccountsId is not null).Select(a => a.Id).ToHashSet();
        return answer.Suppliers
            .Where(g => g.Supplier >= 1 && g.Supplier <= suppliers.Count && ids.Contains(g.ArticleId))
            .DistinctBy(g => g.Supplier)
            .Select(g => new CostSuggestion(suppliers[g.Supplier - 1].Key, g.ArticleId, g.Reason.Length <= 120 ? g.Reason : g.Reason[..120] + "…", g.Confidence == AiConfidence.Certain))
            .ToList();
    }
}
