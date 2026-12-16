using InvoiceApp.Data;
using InvoiceApp.Services;
using InvoiceCollector.Ai;
using Microsoft.AspNetCore.DataProtection;
using static InvoiceApp.Tests.TestHost;

namespace InvoiceApp.Tests;

/// <summary>Võlts-AI: jätab küsimuse meelde ja vastab ette antud vastusega.</summary>
sealed class FakeAi(Func<string, object> answer) : IStructuredAi
{
    public List<string> Prompts { get; } = [];

    public Task<T> AskAsync<T>(string system, string user, CancellationToken ct = default) where T : class, new()
    {
        Prompts.Add(user);
        return Task.FromResult((T)answer(user));
    }
}

public class AutoFillTests
{
    static (BankService Bank, PayrollService Payroll) Services(TestHost host)
    {
        var bank = new BankService(host.Db, TimeProvider.System);
        return (bank, new PayrollService(host.Db, new EphemeralDataProtectionProvider(), bank));
    }

    [Fact]
    public async Task Next_month_repeats_the_decision_made_last_month()
    {
        using var host = new TestHost();
        var (bank, _) = Services(host);
        await bank.ImportAsync(Bilderman.Id, Camt.Statement(("2026-10-05", -12.40m, null, "(..4411) 2026-10-04 RIMI Tallinn")));
        var oct = Assert.Single(await bank.ListAsync(Bilderman.Id, Period.Month(2026, 10)));
        await bank.SetAsync(Bilderman.Id, oct.Id, BankKind.ExpenseWithoutInvoice, null, null, null, "kohvi koosolekule");

        await bank.ImportAsync(Bilderman.Id, Camt.Statement(("2026-11-07", -11.80m, null, "(..4411) 2026-11-06 RIMI Tartu")));
        var nov = Assert.Single(await bank.ListAsync(Bilderman.Id, Period.Month(2026, 11)));

        Assert.Equal((BankKind.ExpenseWithoutInvoice, "ajalugu", null), (nov.Kind, nov.SuggestedBy, nov.Flag));
        Assert.Equal(1, await bank.ConfirmSuggestionsAsync(Bilderman.Id, Period.Month(2026, 11)));
    }

    [Fact]
    public async Task Ai_sees_labels_not_names_or_accounts_and_flagged_rows_wait_for_a_human()
    {
        using var host = new TestHost();
        var (bank, payroll) = Services(host);
        var kert = await payroll.SavePersonAsync(Bilderman.Id, new PersonInput(null, "Kert Treikelder", null, "EE001", true, InvoiceCollector.Payroll.ContractType.Employment, 2000m, 0.02m, 700m, true));
        await bank.ImportAsync(Bilderman.Id, Camt.Statement(
            ("2026-11-05", -1657.84m, "KERT TREIKELDER", "november"),
            ("2026-11-06", -35.20m, null, "(..4411) 2026-11-06 PRISMA Tallinn"),
            ("2026-11-07", -15m, null, "(..4411) 2026-11-07 EUROPARK")));

        var ai = new FakeAi(_ => new InvoiceCollector.Bank.BankRowAnswer
        {
            Rows =
            [
                new() { Row = 1, Kind = InvoiceCollector.Bank.AiBankKind.Salary, Confidence = InvoiceCollector.Bank.AiConfidence.Certain, Reason = "igakuine summa", Person = "P1" },
                new() { Row = 2, Kind = InvoiceCollector.Bank.AiBankKind.Private, Confidence = InvoiceCollector.Bank.AiConfidence.Likely, Reason = "toidupood" },
                new() { Row = 3, Kind = InvoiceCollector.Bank.AiBankKind.ExpenseWithoutInvoice, Confidence = InvoiceCollector.Bank.AiConfidence.Certain, Reason = "parkimine" },
            ],
        });

        var applied = await bank.SuggestWithAiAsync(Bilderman.Id, Period.Month(2026, 11), ai);

        Assert.Equal(3, applied);
        var prompt = Assert.Single(ai.Prompts);
        Assert.DoesNotContain("Treikelder", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("EE38", prompt);
        Assert.Contains("P1 = omanik", prompt);

        var rows = await bank.ListAsync(Bilderman.Id, Period.Month(2026, 11));
        Assert.Equal((BankKind.Salary, kert, "AI"), (rows[0].Kind, rows[0].PersonId, rows[0].SuggestedBy));
        Assert.Equal((BankKind.PrivateOwed, kert), (rows[1].Kind, rows[1].PersonId));        // ainus omanik
        Assert.NotNull(rows[1].Flag);

        Assert.Equal(2, await bank.ConfirmSuggestionsAsync(Bilderman.Id, Period.Month(2026, 11)));   // palk + parkimine
        rows = await bank.ListAsync(Bilderman.Id, Period.Month(2026, 11));
        Assert.False(rows[1].Confirmed);                                                    // isiklik ost ootab inimest
    }
}
