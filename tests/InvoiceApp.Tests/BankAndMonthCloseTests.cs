using System.Globalization;
using System.Text;
using InvoiceApp.Data;
using InvoiceApp.Services;
using Microsoft.AspNetCore.DataProtection;
using static InvoiceApp.Tests.TestHost;

namespace InvoiceApp.Tests;

/// <summary>Väljavõte testidesse: iga rida (kuupäev, summa, nimi, selgitus).</summary>
static class Camt
{
    public static byte[] Statement(params (string Date, decimal Amount, string? Name, string? Text)[] rows)
    {
        var sb = new StringBuilder("""<?xml version="1.0" encoding="UTF-8"?><Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02"><BkToCstmrStmt><Stmt><Acct><Id><IBAN>EE387700771000000001</IBAN></Id></Acct>""");
        var i = 0;
        foreach (var (date, amount, name, text) in rows)
        {
            var debit = amount < 0;
            var party = name is null ? "" : debit ? $"<RltdPties><Cdtr><Nm>{name}</Nm></Cdtr></RltdPties>" : $"<RltdPties><Dbtr><Nm>{name}</Nm></Dbtr></RltdPties>";
            sb.Append($"<Ntry><Amt Ccy=\"EUR\">{Math.Abs(amount).ToString(CultureInfo.InvariantCulture)}</Amt><CdtDbtInd>{(debit ? "DBIT" : "CRDT")}</CdtDbtInd><Sts>BOOK</Sts>")
              .Append($"<BookgDt><Dt>{date}</Dt></BookgDt><AcctSvcrRef>R{date}-{i++}-{amount}</AcctSvcrRef>")
              .Append($"<NtryDtls><TxDtls>{party}<RmtInf><Ustrd>{text}</Ustrd></RmtInf></TxDtls></NtryDtls></Ntry>");
        }
        sb.Append("</Stmt></BkToCstmrStmt></Document>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}

public class BankServiceTests
{
    static BankService Bank(TestHost host) => new(host.Db, TimeProvider.System);

    [Fact]
    public async Task Import_links_invoice_and_skips_rows_seen_before()
    {
        using var host = new TestHost();
        var invoice = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());
        var bank = Bank(host);
        var file = Camt.Statement(("2026-11-10", -1240m, "TARNIJA NAIDE AS", "arve 2026-118"), ("2026-11-30", -2.5m, null, "Kuutasu"));

        var first = await bank.ImportAsync(Bilderman.Id, file);
        var again = await bank.ImportAsync(Bilderman.Id, file);

        Assert.Equal((2, 0), (first.Added, first.AlreadyThere));
        Assert.Equal((0, 2), (again.Added, again.AlreadyThere));
        var rows = await bank.ListAsync(Bilderman.Id, Period.Month(2026, 11));
        Assert.Equal(BankKind.PurchaseInvoice, rows[0].Kind);
        Assert.Equal(invoice.Id, rows[0].DocumentId);
        Assert.Equal(BankKind.BankFee, rows[1].Kind);
        Assert.All(rows, r => Assert.False(r.Confirmed));                 // kood pakub, inimene kinnitab

        Assert.Equal(2, await bank.ConfirmSuggestionsAsync(Bilderman.Id, Period.Month(2026, 11)));
        var paid = await bank.PaymentsAsync(Bilderman.Id, [invoice.Id]);
        Assert.Equal(new DateOnly(2026, 11, 10), paid[invoice.Id]);
    }

    [Fact]
    public async Task Rematch_finds_invoice_that_arrived_later_but_keeps_confirmed_rows()
    {
        using var host = new TestHost();
        var bank = Bank(host);
        await bank.ImportAsync(Bilderman.Id, Camt.Statement(("2026-11-10", -1240m, "Tarnija Näide AS", null)));
        var row = Assert.Single(await bank.ListAsync(Bilderman.Id, Period.Month(2026, 11)));
        Assert.Equal(BankKind.Unexplained, row.Kind);

        var invoice = await host.UploadAndProcessAsync(Bilderman.Id, "hiljem.pdf", Invoices.Purchase());
        await bank.RematchAsync(Bilderman.Id, Period.Month(2026, 11));

        row = Assert.Single(await bank.ListAsync(Bilderman.Id, Period.Month(2026, 11)));
        Assert.Equal(invoice.Id, row.DocumentId);
    }

    [Fact]
    public async Task Other_organization_cannot_change_rows()
    {
        using var host = new TestHost();
        var bank = Bank(host);
        await bank.ImportAsync(Bilderman.Id, Camt.Statement(("2026-11-10", -50m, "Keegi", null)));
        var row = Assert.Single(await bank.ListAsync(Bilderman.Id, Period.Month(2026, 11)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => bank.SetAsync(Other.Id, row.Id, BankKind.ExpenseWithoutInvoice, null, null, null, null));
        Assert.Empty(await bank.ListAsync(Other.Id, Period.Month(2026, 11)));
    }

    [Fact]
    public async Task Rejects_files_that_are_not_bank_statements()
    {
        using var host = new TestHost();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Bank(host).ImportAsync(Bilderman.Id, Pdf("x")));
    }
}

public class MonthCloseTests
{
    static (BankService Bank, PeopleService People) Services(TestHost host) =>
        (new BankService(host.Db, TimeProvider.System), new PeopleService(host.Db));

    static PersonInput Kert(Guid? id = null) =>
        new(id, "Kert Treikelder", "EE001", IsOwner: true, ContractType.Employment, SocialTaxMinimum: true);

    static readonly Organization VatOrg = new() { Name = Bilderman.Name, RegCode = Bilderman.RegCode, VatNumber = "EE102345678" };

    static async Task<MonthClose> CloseAsync(TestHost host, BankService bank, PeopleService people, Period period)
    {
        var docs = await host.Documents.ListAsync(Bilderman.Id, period);
        var persons = await people.PeopleAsync(Bilderman.Id);
        var balances = new Dictionary<Guid, decimal>();
        foreach (var owner in persons.Where(p => p.IsOwner))
            balances[owner.Id] = await bank.OwnerBalanceAsync(Bilderman.Id, owner.Id, period.ToInclusive);
        return MonthClose.Build(VatOrg, MonthReport.Build(period, docs), docs, await bank.ListAsync(Bilderman.Id, period), persons, balances);
    }

    [Fact]
    public async Task Owner_debt_and_reimbursement_without_invoice_are_flagged()
    {
        using var host = new TestHost();
        var (bank, people) = Services(host);
        var kert = await people.SavePersonAsync(Bilderman.Id, Kert());
        await bank.ImportAsync(Bilderman.Id, Camt.Statement(
            ("2026-12-03", -250m, null, "(..4411) Kaubamaja"),
            ("2026-12-04", -40m, "KERT TREIKELDER", "kulud")));
        var rows = await bank.ListAsync(Bilderman.Id, Period.Month(2026, 12));
        await bank.SetAsync(Bilderman.Id, rows[0].Id, BankKind.PrivateOwed, null, kert, null, null);
        await bank.SetAsync(Bilderman.Id, rows[1].Id, BankKind.ExpenseReimbursement, null, kert, null, null);

        Assert.Equal(-250m, await bank.OwnerBalanceAsync(Bilderman.Id, kert, new DateOnly(2026, 12, 31)));
        var item = (await CloseAsync(host, bank, people, Period.Month(2026, 12))).Items.Single(i => i.Title == "Inimestele tehtud maksed");
        Assert.Equal(CheckState.Problem, item.State);
        Assert.Contains("võlgneb firmale 250,00", item.Detail);
        Assert.Contains("§ 159", item.Detail);
        Assert.Contains("Kuluhüvitis", item.Detail);
    }

    [Fact]
    public async Task Employee_without_pay_is_warned_about_minimum_social_tax()
    {
        using var host = new TestHost();
        var (bank, people) = Services(host);
        await people.SavePersonAsync(Bilderman.Id, Kert());

        var item = (await CloseAsync(host, bank, people, Period.Month(2027, 1))).Items.Single(i => i.Title == "Inimestele tehtud maksed");

        Assert.Equal(CheckState.Problem, item.State);
        Assert.Contains("sotsiaalmaks kuumääralt", item.Detail);
    }

    [Fact]
    public async Task Month_close_lists_what_is_left_and_points_to_e_arveldaja()
    {
        using var host = new TestHost();
        var (bank, people) = Services(host);
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());
        var sale = await host.UploadAndProcessAsync(Bilderman.Id, "muuk.pdf", Invoices.Sale());
        await host.Documents.ConfirmAsync(Bilderman.Id, doc.Id);
        await host.Documents.ConfirmAsync(Bilderman.Id, sale.Id);
        await bank.ImportAsync(Bilderman.Id, Camt.Statement(("2026-11-10", -1240m, "Tarnija Näide AS", null), ("2026-11-15", -60m, "Tundmatu OÜ", null)));

        var close = await CloseAsync(host, bank, people, Period.Month(2026, 11));

        Assert.False(close.Ready);
        Assert.Equal(CheckState.Problem, close.Items.Single(i => i.Title == "Pangaread selgitatud").State);
        var vat = close.Items.Single(i => i.Title == "Käibemaksu andmed");
        Assert.Equal(CheckState.NotNeeded, vat.State);
        Assert.Contains("e-arveldajas, tähtaeg 21.12.2026", vat.Detail);     // 20.12.2026 on pühapäev
        Assert.Equal(CheckState.Todo, close.Items.Single(i => i.Title == "e-arveldaja").State);   // ühendamata
        Assert.DoesNotContain(close.Items, i => i.Title.Contains("TSD"));
    }
}
