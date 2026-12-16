using System.Text.Json.Nodes;
using InvoiceCollector.Ai;
using InvoiceCollector.Bank;
using InvoiceCollector.EArveldaja;

namespace InvoiceCollector.Tests;

public class BankHistoryTests
{
    static BankEntry E(decimal amount, string? name = null, string? text = null, int day = 10, int month = 11, string? iban = null) =>
        new("EE38", new DateOnly(2026, month, day), amount, "EUR", name, iban, null, text, Guid.NewGuid().ToString(), null);

    [Fact]
    public void Card_payments_are_keyed_by_merchant_not_date_or_city()
    {
        Assert.Equal(BankHistory.Key(E(-5m, text: "(..4411) 2026-11-03 12:34 BOLT.EU/O/2611 Tallinn")),
                     BankHistory.Key(E(-7m, text: "(..4411) 2026-12-01 08:10 BOLT.EU/O/2612 Tartu")));
        Assert.Equal("nimi:telia eesti", BankHistory.Key(E(-30m, "TELIA EESTI AS")));
    }

    [Fact]
    public void Same_counterparty_gets_the_earlier_decision()
    {
        var history = new[] { new HistoryRow(E(-12m, text: "(..4411) RIMI Tallinn", month: 10), BankKind.PrivateOwed, Guid.Empty) };
        var guess = BankHistory.Guess(E(-20m, text: "(..4411) 2026-11-05 RIMI Tartu"), null, history)!;
        Assert.Equal(BankKind.PrivateOwed, guess.Kind);
        Assert.Contains("nagu", guess.Reason);
    }

    [Fact]
    public void Earlier_invoice_supplier_without_invoice_now_is_flagged_missing()
    {
        var history = new[] { new HistoryRow(E(-30m, "Telia Eesti AS", month: 10), BankKind.PurchaseInvoice, null) };
        var guess = BankHistory.Guess(E(-31m, "TELIA EESTI AS"), null, history)!;
        Assert.Equal(BankKind.Unexplained, guess.Kind);
        Assert.Contains("arve puudu", guess.Flag);
    }

    [Fact]
    public void Person_payment_repeats_only_with_same_amount()
    {
        var owner = Guid.NewGuid();
        var history = new[]
        {
            new HistoryRow(E(-1657.84m, "Kert Treikelder", month: 10), BankKind.Salary, owner),
            new HistoryRow(E(-5000m, "Kert Treikelder", month: 9), BankKind.Dividend, owner),
        };
        Assert.Equal(BankKind.Salary, BankHistory.Guess(E(-1657.84m, "Kert Treikelder"), owner, history)!.Kind);
        Assert.Null(BankHistory.Guess(E(-800m, "Kert Treikelder"), owner, history));        // uus summa – küsib
    }

    [Fact]
    public void Duplicates_unusual_amounts_and_new_big_payees_are_flagged()
    {
        var a = E(-49.90m, "Zone Media OÜ", day: 3);
        var b = E(-49.90m, "Zone Media OÜ", day: 5);
        Assert.Contains(BankHistory.Flags(a, BankKind.ExpenseWithoutInvoice, [], [a, b]), f => f.Contains("topelt"));

        var history = new[] { -30m, -31m, -29m }.Select(x => new HistoryRow(E(x, "Parkimine OÜ", month: 9), BankKind.ExpenseWithoutInvoice, null)).ToList();
        Assert.Contains(BankHistory.Flags(E(-300m, "Parkimine OÜ"), BankKind.ExpenseWithoutInvoice, history, []), f => f.Contains("erineb tavalisest"));
        Assert.Empty(BankHistory.Flags(E(-32m, "Parkimine OÜ"), BankKind.ExpenseWithoutInvoice, history, []));

        Assert.Contains(BankHistory.Flags(E(-900m, "Keegi Uus OÜ"), BankKind.ExpenseWithoutInvoice, [], []), f => f.Contains("uus saaja"));
        Assert.Empty(BankHistory.Flags(E(-900m, "Tarnija AS"), BankKind.PurchaseInvoice, [], []));   // arve kinnitab summa
    }
}

public class BankAiClassifierTests
{
    static AiBankRow Row(decimal amount, string? person = null) =>
        new(new BankEntry("EE38", new DateOnly(2026, 11, 10), amount, "EUR", "X", null, null, "kirjeldus", "r", null), person);

    static readonly AiPersonInfo[] People = [new("P1", "omanik, tööleping")];

    static BankRowGuess G(int row, AiBankKind kind, AiConfidence c = AiConfidence.Certain, string? person = null) =>
        new() { Row = row, Kind = kind, Confidence = c, Reason = "põhjus", Person = person };

    [Fact]
    public void Model_answer_is_checked_before_use()
    {
        var rows = new[] { Row(-12m), Row(-1657.84m, "P1"), Row(-30m), Row(50m), Row(-5m) };
        var answer = new BankRowAnswer
        {
            Rows =
            [
                G(1, AiBankKind.Private),                                 // isiklik → üle vaatamiseks
                G(2, AiBankKind.Salary, person: "p1"),                    // silt suurtähetundetu
                G(3, AiBankKind.Salary),                                  // palk ilma inimeseta → ei
                G(4, AiBankKind.BankFee),                                 // laekumine ei saa olla pangatasu → ei
                G(5, AiBankKind.ExpenseWithoutInvoice, AiConfidence.Likely),
                G(9, AiBankKind.TaxPayment),                              // rida pole olemas → ei
                G(1, AiBankKind.TaxPayment),                              // teine vastus samale reale → ei
            ],
        };

        var result = BankAiClassifier.Validate(answer, rows, People);

        Assert.Equal(new[] { 0, 1, 4 }, result.Select(r => r.Index));
        Assert.Equal((BankKind.PrivateOwed, "võib olla isiklik ost – kas maksad tagasi või erisoodustus?"), (result[0].Kind, result[0].Flag));
        Assert.Equal((BankKind.Salary, "P1", null), (result[1].Kind, result[1].PersonLabel, result[1].Flag));
        Assert.StartsWith("AI pole kindel", result[2].Flag);
    }

    [Fact]
    public void Prompt_uses_labels_and_history_but_no_accounts()
    {
        var row = new AiBankRow(new BankEntry("EE38", new DateOnly(2026, 11, 10), -100m, "EUR", null, null, "123", "dividend", "r", null), "P1");
        var prompt = BankAiClassifier.UserPrompt("Firma OÜ", [row], People, [new AiHistoryExample("Telia Eesti AS", BankKind.PurchaseInvoice)]);
        Assert.Contains("teine pool: P1", prompt);
        Assert.Contains("Telia Eesti AS → ostuarve", prompt);
        Assert.DoesNotContain("EE38", prompt);
    }

    [Fact]
    public void OpenAi_schema_is_strict_down_to_list_items()
    {
        var schema = OpenAiStructuredAi.StrictSchemaOf<BankRowAnswer>().ToJsonString();
        var root = JsonNode.Parse(schema)!;
        Assert.False((bool)root["additionalProperties"]!);
        Assert.Contains("\"person\"", schema);
        Assert.DoesNotContain("\"additionalProperties\":true", schema);
        Assert.Contains("missing_invoice", schema);
    }
}

public class CostAiAdvisorTests
{
    [Fact]
    public void Only_listed_articles_are_accepted()
    {
        var suppliers = new[] { new CostSupplier("reg:1", "Telia Eesti AS", "EE", null, 30m, "EUR"), new CostSupplier("reg:2", "Circle K", "EE", null, 60m, "EUR") };
        var articles = new[] { new EPurchaseArticle(7, "Sidekulud", 5300, 2), new EPurchaseArticle(8, "Pealkiri", null, 1) };
        var answer = new CostAnswer
        {
            Suppliers =
            [
                new CostGuess { Supplier = 1, ArticleId = 7, Confidence = AiConfidence.Certain, Reason = "telekom" },
                new CostGuess { Supplier = 2, ArticleId = 8, Confidence = AiConfidence.Certain, Reason = "pealkiri pole kulu" },
                new CostGuess { Supplier = 2, ArticleId = 999, Confidence = AiConfidence.Likely, Reason = "väljamõeldud id" },
            ],
        };

        var result = CostAiAdvisor.Validate(answer, suppliers, articles);

        var only = Assert.Single(result);
        Assert.Equal(("reg:1", 7, true), (only.SupplierKey, only.ArticleId, only.Certain));
    }
}
