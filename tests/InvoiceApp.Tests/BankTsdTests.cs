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

public class TsdTests
{
    static (BankService Bank, PayrollService Payroll) Services(TestHost host)
    {
        var bank = new BankService(host.Db, TimeProvider.System);
        return (bank, new PayrollService(host.Db, new EphemeralDataProtectionProvider(), bank));
    }

    static PersonInput Kert(Guid? id = null) =>
        new(id, "Kert Treikelder", "59912310001" /* väljamõeldud: sünniaeg 2099 */, "EE001", IsOwner: true, ContractType.Employment, 2000m, 0.02m, 700m, SocialTaxMinimum: true);

    [Fact]
    public async Task Salary_dividend_benefit_and_mileage_add_up_and_net_is_checked()
    {
        using var host = new TestHost();
        var (bank, payroll) = Services(host);
        var kert = await payroll.SavePersonAsync(Bilderman.Id, Kert());
        var dec = Period.Month(2026, 12);

        await bank.ImportAsync(Bilderman.Id, Camt.Statement(
            ("2026-12-05", -1657.84m, "KERT TREIKELDER", "palk november"),
            ("2026-12-10", -780m, "KERT TREIKELDER", "dividend"),
            ("2026-12-11", -100m, null, "(..4411) Rimi Tallinn"),
            ("2026-12-12", -400m, "KERT TREIKELDER", "km november")));
        var rows = await bank.ListAsync(Bilderman.Id, dec);
        await bank.SetAsync(Bilderman.Id, rows[0].Id, BankKind.Salary, null, kert, "2026-11", null);
        await bank.SetAsync(Bilderman.Id, rows[1].Id, BankKind.Dividend, null, kert, null, "osanike otsus 01.12");
        await bank.SetAsync(Bilderman.Id, rows[2].Id, BankKind.FringeBenefit, null, kert, null, null);
        await bank.SetAsync(Bilderman.Id, rows[3].Id, BankKind.Mileage, null, kert, "2026-11", null);
        await payroll.SetPayrollAsync(Bilderman.Id, kert, dec, Period.Month(2026, 11), 2000m);
        await payroll.AddTripAsync(Bilderman.Id, kert, new DateOnly(2026, 11, 14), "Tallinn – Tartu – Tallinn", "kliendikohtumine", 0, 10000, 10380);   // 380 km → 190 €

        var tsd = await payroll.BuildTsdAsync(Bilderman.Id, dec);

        Assert.DoesNotContain(tsd.Findings, f => f.Severity == Severity.Bad);
        Assert.Equal(1657.84m, tsd.Payroll.Single().Result.Net);
        Assert.Equal(220m, tsd.Dividends.Single().CorporateTax);               // 780 × 22/78
        var mileage = tsd.Mileage.Single();
        Assert.Equal((380m, 190m, 210m), (mileage.Result.Kilometres, mileage.Result.TaxFree, mileage.Result.Excess));
        Assert.Equal(2, tsd.Benefits.Count);                                   // isiklik ost + km üle piiri
        Assert.Equal("4030", tsd.Benefits.Single(b => b.Code is not null).Code);

        var benefitTax = EstonianPayroll.Benefit(100m, tsd.Year).Total + EstonianPayroll.Benefit(210m, tsd.Year).Total;
        Assert.Equal(1018.16m + 220m + benefitTax, tsd.Total);
        Assert.Equal(new DateOnly(2027, 1, 11), tsd.DueDate);                  // 10.01.2027 on pühapäev
    }

    [Fact]
    public async Task Net_mismatch_and_missing_gross_are_reported_with_suggestion()
    {
        using var host = new TestHost();
        var (bank, payroll) = Services(host);
        var kert = await payroll.SavePersonAsync(Bilderman.Id, Kert());
        await bank.ImportAsync(Bilderman.Id, Camt.Statement(("2026-12-05", -1657.84m, "KERT TREIKELDER", null)));
        var row = Assert.Single(await bank.ListAsync(Bilderman.Id, Period.Month(2026, 12)));
        await bank.SetAsync(Bilderman.Id, row.Id, BankKind.Salary, null, kert, "2026-11", null);

        var missing = await payroll.BuildTsdAsync(Bilderman.Id, Period.Month(2026, 12));
        Assert.Contains(missing.Findings, f => f.Severity == Severity.Bad && f.Text.Contains("Sellest netost tuleb bruto"));   // pakub brutot

        await payroll.SetPayrollAsync(Bilderman.Id, kert, Period.Month(2026, 12), Period.Month(2026, 11), 2100m);
        var wrong = await payroll.BuildTsdAsync(Bilderman.Id, Period.Month(2026, 12));
        Assert.Contains(wrong.Findings, f => f.Severity == Severity.Bad && f.Text.Contains("vahe"));
    }

    [Fact]
    public async Task Owner_debt_and_reimbursement_without_invoice_are_flagged()
    {
        using var host = new TestHost();
        var (bank, payroll) = Services(host);
        var kert = await payroll.SavePersonAsync(Bilderman.Id, Kert());
        await bank.ImportAsync(Bilderman.Id, Camt.Statement(
            ("2026-12-03", -250m, null, "(..4411) Kaubamaja"),
            ("2026-12-04", -40m, "KERT TREIKELDER", "kulud")));
        var rows = await bank.ListAsync(Bilderman.Id, Period.Month(2026, 12));
        await bank.SetAsync(Bilderman.Id, rows[0].Id, BankKind.PrivateOwed, null, kert, null, null);
        await bank.SetAsync(Bilderman.Id, rows[1].Id, BankKind.ExpenseReimbursement, null, kert, null, null);

        Assert.Equal(-250m, await bank.OwnerBalanceAsync(Bilderman.Id, kert, new DateOnly(2026, 12, 31)));
        var tsd = await payroll.BuildTsdAsync(Bilderman.Id, Period.Month(2026, 12));
        Assert.Contains(tsd.Findings, f => f.Severity == Severity.Bad && f.Text.Contains("võlgneb firmale 250,00") && f.Text.Contains("§ 159"));
        Assert.Contains(tsd.Findings, f => f.Severity == Severity.Bad && f.Text.Contains("Kuluhüvitis"));
    }

    [Fact]
    public async Task Employee_without_pay_still_owes_minimum_social_tax()
    {
        using var host = new TestHost();
        var (_, payroll) = Services(host);
        await payroll.SavePersonAsync(Bilderman.Id, Kert());

        var tsd = await payroll.BuildTsdAsync(Bilderman.Id, Period.Month(2027, 1));

        Assert.False(tsd.IsEmpty);                                        // TSD tuleb esitada
        Assert.Equal(312.18m, tsd.MinimumSocialTax.Single().SocialTax);   // 946 × 33%
        Assert.Equal(312.18m, tsd.Total);
    }

    [Fact]
    public async Task Personal_code_is_validated_and_stored_encrypted()
    {
        using var host = new TestHost();
        var (_, payroll) = Services(host);
        await Assert.ThrowsAsync<InvalidOperationException>(() => payroll.SavePersonAsync(Bilderman.Id, Kert() with { PersonalCode = "37605030290" }));

        await payroll.SavePersonAsync(Bilderman.Id, Kert());
        var person = Assert.Single(await payroll.PeopleAsync(Bilderman.Id));
        Assert.DoesNotContain("59912310001", person.PersonalCodeProtected);
        Assert.Equal("…0299", person.PersonalCodeHint);
        Assert.Equal("59912310001", payroll.PersonalCode(person));
        Assert.Empty(await payroll.PeopleAsync(Other.Id));
    }

    [Theory]
    [InlineData("1234561", true)]
    [InlineData("14827363", true)]
    [InlineData("1234560", false)]
    public void Reference_number_check_digit(string reference, bool valid) =>
        Assert.Equal(valid, OrganizationSettings.IsValidReference(reference));

    [Fact]
    public async Task Month_close_lists_what_is_left()
    {
        using var host = new TestHost();
        var (bank, payroll) = Services(host);
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());
        var sale = await host.UploadAndProcessAsync(Bilderman.Id, "muuk.pdf", Invoices.Sale());
        await host.Documents.ConfirmAsync(Bilderman.Id, doc.Id);
        await host.Documents.ConfirmAsync(Bilderman.Id, sale.Id);
        await bank.ImportAsync(Bilderman.Id, Camt.Statement(("2026-11-10", -1240m, "Tarnija Näide AS", null), ("2026-11-15", -60m, "Tundmatu OÜ", null)));

        var nov = Period.Month(2026, 11);
        var docs = await host.Documents.ListAsync(Bilderman.Id, nov);
        var org = new Organization { Name = Bilderman.Name, RegCode = Bilderman.RegCode, VatNumber = "EE102345678" };
        var close = MonthClose.Build(org, MonthReport.Build(nov, docs), docs, await bank.ListAsync(Bilderman.Id, nov),
            await payroll.BuildTsdAsync(Bilderman.Id, nov), null);

        Assert.False(close.Ready);
        Assert.Equal(CheckState.Problem, close.Items.Single(i => i.Title == "Pangaread selgitatud").State);
        Assert.Equal(CheckState.NotNeeded, close.Items.Single(i => i.Title.StartsWith("Tulu-")).State);
        Assert.Contains(close.Payments, p => p.What.Contains("KMD") && p.Due == new DateOnly(2026, 12, 21));   // 20.12.2026 on pühapäev
    }
}
