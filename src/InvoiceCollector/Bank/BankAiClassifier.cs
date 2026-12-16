using System.Globalization;
using System.Text;
using Anthropic.Helpers;
using InvoiceCollector.Ai;

namespace InvoiceCollector.Bank;

/// <summary>Mida AI pangarea kohta pakkuda tohib. Arvega sidumist AI ei tee – seda teeb kood summa ja nime järgi.</summary>
public enum AiBankKind
{
    /// <summary>Firma ost, millele peaks olema arve, aga seda pole programmis – otsi postist.</summary>
    MissingInvoice,
    /// <summary>Firma kulu, millele arvet ei tule (riigilõiv, parkimisautomaat, trahv, pangatasu laadne).</summary>
    ExpenseWithoutInvoice,
    /// <summary>Netopalk töötajale.</summary>
    Salary,
    /// <summary>Dividend osanikule.</summary>
    Dividend,
    /// <summary>Isikliku auto km-hüvitis.</summary>
    Mileage,
    /// <summary>Laen omaniku ja firma vahel või selle tagasimakse.</summary>
    OwnerAccount,
    /// <summary>Tõenäoliselt isiklik ost firma rahaga (toidupood, riided, meelelahutus).</summary>
    Private,
    /// <summary>Makse Maksu- ja Tolliametile või tagastus.</summary>
    TaxPayment,
    /// <summary>Panga teenustasu.</summary>
    BankFee,
    /// <summary>Ülekanne firma enda kontode vahel.</summary>
    OwnTransfer,
    /// <summary>Intressitulu.</summary>
    Interest,
    /// <summary>Raha tagasi tarnijalt (tagastatud ost, ülemakse).</summary>
    Refund,
    /// <summary>Muu tulu (toetus, kindlustushüvitis).</summary>
    OtherIncome,
    /// <summary>Ei oska öelda.</summary>
    Unknown,
}

public enum AiConfidence
{
    /// <summary>Kindel.</summary>
    Certain,
    /// <summary>Tõenäoline.</summary>
    Likely,
    /// <summary>Pole kindel.</summary>
    Unsure,
}

public sealed class BankRowGuess
{
    [SchemaProperty("Rea number sisendist (R1 → 1).")]
    public int Row { get; set; }

    [SchemaProperty("Lühike põhjendus eesti keeles, kuni 12 sõna.")]
    public string Reason { get; set; } = "";

    public AiBankKind Kind { get; set; }

    public AiConfidence Confidence { get; set; }

    [SchemaProperty("Kui makse on seotud sisendis toodud inimesega: tema silt (nt P1). Muidu tühi.")]
    public string? Person { get; set; }
}

public sealed class BankRowAnswer
{
    public List<BankRowGuess> Rows { get; set; } = [];
}

/// <summary>Rida AI-le: ainult see, mida otsustamiseks vaja. IBAN-e ega isikukoode ei saadeta.</summary>
public sealed record AiBankRow(BankEntry Entry, string? PersonLabel);

public sealed record AiPersonInfo(string Label, string Role);

/// <summary>Kinnitatud otsus ajaloost, näiteks AI-le („seda saajat märgiti varem nii“).</summary>
public sealed record AiHistoryExample(string Counterparty, BankKind Kind);

public sealed record AiBankSuggestion(int Index, BankKind Kind, string? PersonLabel, string Reason, AiConfidence Confidence, string? Flag);

/// <summary>
/// AI pakub pangareale liigi; kood kontrollib vastuse: lubatud ainult suunaga sobivad liigid,
/// inimese silt peab olema sisendis, isiklik ost ja ebakindlus märgitakse alati üle vaatamiseks.
/// </summary>
public static class BankAiClassifier
{
    public const int MaxRows = 40;

    public static string SystemPrompt => """
        Oled Eesti mikroettevõtte raamatupidamise abiline. Saad pangaväljavõtte read, mida reeglid ei osanud
        selgitada. Paku iga rea kohta liik (kind). Reeglid:
        - Ära arva arvet: kui tegu on firma ostuga, millele peaks olema arve (teenused, tarkvara, kaubad), vali missing_invoice.
        - salary, dividend, mileage, owner_account ainult inimestele, kes on sisendis siltidega (P1…). Muul juhul ära vali neid.
        - Kaardimakse toidupoes, restoranis, riidepoes, meelelahutuses vms on tõenäoliselt isiklik (private), kui sisendist ei paista ärilist põhjust.
        - Maksu- ja Tolliamet → tax_payment. Panga tasu → bank_fee. Riigilõiv, parkimine, trahv → expense_without_invoice.
        - Intress → interest. Raha tagasi tarnijalt (tagastatud ost, ülemakse) → refund.
        - Muu laekumine, mis pole müük ega laen → other_income. Oma kontode vahel → own_transfer.
        - Kui ei tea, vali unknown. confidence = certain ainult siis, kui oled päriselt kindel.
        - Varem kinnitatud otsused näitavad, kuidas see ettevõte samu asju märgib – järgi neid.
        - Põhjendus lühike, eesti keeles. Vasta igale reale täpselt korra.
        """;

    public static string UserPrompt(string companyName, IReadOnlyList<AiBankRow> rows, IReadOnlyList<AiPersonInfo> people, IReadOnlyList<AiHistoryExample> history)
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"Ettevõte: {companyName}");
        if (people.Count > 0)
            sb.AppendLine("Inimesed: " + string.Join("; ", people.Select(p => $"{p.Label} = {p.Role}")));
        if (history.Count > 0)
        {
            sb.AppendLine("Varem kinnitatud (teine pool → liik):");
            foreach (var h in history.Take(40))
                sb.AppendLine($"- {h.Counterparty} → {HistoryName(h.Kind)}");
        }
        sb.AppendLine();
        sb.AppendLine("Read:");
        for (var i = 0; i < rows.Count; i++)
        {
            var e = rows[i].Entry;
            var who = rows[i].PersonLabel ?? e.CounterpartyName ?? "—";
            sb.AppendLine($"R{i + 1}: {e.BookingDate:yyyy-MM-dd} {(e.IsIncoming ? "laekumine" : "väljaminek")} {Math.Abs(e.Amount).ToString("0.00", c)} {e.Currency}; teine pool: {who}; selgitus: {e.Description ?? "—"}; viide: {e.Reference ?? "—"}");
        }
        return sb.ToString();
    }

    public static async Task<IReadOnlyList<AiBankSuggestion>> SuggestAsync(
        IStructuredAi ai, string companyName, IReadOnlyList<AiBankRow> rows, IReadOnlyList<AiPersonInfo> people,
        IReadOnlyList<AiHistoryExample> history, CancellationToken ct = default)
    {
        if (rows.Count == 0)
            return [];
        if (rows.Count > MaxRows)
            throw new ArgumentException($"Korraga kuni {MaxRows} rida.", nameof(rows));
        var answer = await ai.AskAsync<BankRowAnswer>(SystemPrompt, UserPrompt(companyName, rows, people, history), ct);
        return Validate(answer, rows, people);
    }

    /// <summary>Mudeli vastuse kontroll – kõik, mis ei sobi, jääb lihtsalt pakkumata.</summary>
    public static IReadOnlyList<AiBankSuggestion> Validate(BankRowAnswer answer, IReadOnlyList<AiBankRow> rows, IReadOnlyList<AiPersonInfo> people)
    {
        var labels = people.Select(p => p.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<AiBankSuggestion>();
        foreach (var guess in answer.Rows.Where(g => g.Row >= 1 && g.Row <= rows.Count).DistinctBy(g => g.Row))
        {
            var row = rows[guess.Row - 1];
            var incoming = row.Entry.IsIncoming;
            var person = guess.Person is { Length: > 0 } p && labels.Contains(p.Trim()) ? p.Trim().ToUpperInvariant() : row.PersonLabel;
            var reason = Short(guess.Reason);

            (BankKind Kind, string? Flag)? mapped = guess.Kind switch
            {
                AiBankKind.MissingInvoice when !incoming => (BankKind.Unexplained, "arve puudu – otsi postist või lisa PDF"),
                AiBankKind.ExpenseWithoutInvoice when !incoming => (BankKind.ExpenseWithoutInvoice, null),
                AiBankKind.Salary when !incoming && person is not null => (BankKind.Salary, null),
                AiBankKind.Dividend when !incoming && person is not null => (BankKind.Dividend, null),
                AiBankKind.Mileage when !incoming && person is not null => (BankKind.Mileage, null),
                AiBankKind.OwnerAccount when person is not null => (BankKind.OwnerAccount, null),
                // Isiklik ost: maksmise viis (tagasi maksta või erisoodustus) on inimese otsus – alati üle vaatamiseks.
                AiBankKind.Private when !incoming => (BankKind.PrivateOwed, "võib olla isiklik ost – kas maksad tagasi või erisoodustus?"),
                AiBankKind.TaxPayment => (BankKind.TaxPayment, null),
                AiBankKind.BankFee when !incoming => (BankKind.BankFee, null),
                AiBankKind.OwnTransfer => (BankKind.OwnTransfer, null),
                AiBankKind.Interest when incoming => (BankKind.Interest, null),
                // Tagastus: kui ostul oli KM, tuleb see kreeditarvega korrigeerida – alati inimese otsus.
                AiBankKind.Refund when incoming => (BankKind.Refund, "tagastus tarnijalt – kas on kreeditarve?"),
                AiBankKind.OtherIncome when incoming => (BankKind.OtherIncome, "muu tulu – kirjuta märkusesse, mis see on"),
                _ => null,
            };
            if (mapped is not { } m)
                continue;

            var flag = m.Flag ?? (guess.Confidence == AiConfidence.Certain ? null : $"AI pole kindel: {reason}");
            result.Add(new AiBankSuggestion(guess.Row - 1, m.Kind, NeedsPerson(m.Kind) ? person : null, reason, guess.Confidence, flag));
        }
        return result;
    }

    static string HistoryName(BankKind k) => k switch
    {
        BankKind.PurchaseInvoice => "ostuarve (arvega)",
        BankKind.SalesInvoice => "müügiarve laekumine",
        BankKind.ExpenseWithoutInvoice => "expense_without_invoice",
        BankKind.PrivateOwed or BankKind.FringeBenefit => "private",
        BankKind.ExpenseReimbursement => "kuluhüvitis inimesele",
        _ => System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(k.ToString()),
    };

    static bool NeedsPerson(BankKind k) => k is BankKind.Salary or BankKind.Dividend or BankKind.Mileage or BankKind.OwnerAccount or BankKind.PrivateOwed;

    static string Short(string s)
    {
        var t = string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length <= 160 ? t : t[..160] + "…";
    }
}
