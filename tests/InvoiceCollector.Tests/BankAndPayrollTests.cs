using System.Text;
using InvoiceCollector.Bank;

namespace InvoiceCollector.Tests;

public class Camt053ReaderTests
{
    // LHV „XML“ (camt.053.001.02) – väljamõeldud andmed.
    const string V02 = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <GrpHdr><MsgId>1</MsgId><CreDtTm>2026-12-01T08:00:00</CreDtTm></GrpHdr>
            <Stmt>
              <Id>S1</Id>
              <Acct><Id><IBAN>EE38 7700 7710 0000 0001</IBAN></Id><Ccy>EUR</Ccy></Acct>
              <Ntry>
                <Amt Ccy="EUR">1860.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-24</Dt></BookgDt><AcctSvcrRef>A1</AcctSvcrRef>
                <BkTxCd><Domn><Cd>PMNT</Cd><Fmly><Cd>RCDT</Cd><SubFmlyCd>DMCT</SubFmlyCd></Fmly></Domn></BkTxCd>
                <NtryDtls><TxDtls>
                  <RltdPties><Dbtr><Nm>KLIENT NÄIDE OÜ</Nm></Dbtr><DbtrAcct><Id><IBAN>EE112200221000000002</IBAN></Id></DbtrAcct></RltdPties>
                  <RmtInf><Ustrd>Arve B-2026-014</Ustrd></RmtInf>
                </TxDtls></NtryDtls>
              </Ntry>
              <Ntry>
                <Amt Ccy="EUR">1240.00</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-10</Dt></BookgDt><AcctSvcrRef>A2</AcctSvcrRef>
                <NtryDtls><TxDtls>
                  <RltdPties><Cdtr><Nm>TARNIJA NAIDE AS</Nm></Cdtr><CdtrAcct><Id><IBAN>EE331010220000000003</IBAN></Id></CdtrAcct></RltdPties>
                  <RmtInf><Strd><CdtrRefInf><Ref>1234561</Ref></CdtrRefInf></Strd></RmtInf>
                </TxDtls></NtryDtls>
              </Ntry>
              <Ntry>
                <Amt Ccy="EUR">2.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-30</Dt></BookgDt><AcctSvcrRef>A3</AcctSvcrRef>
                <BkTxCd><Domn><Cd>ACMT</Cd><Fmly><Cd>MDOP</Cd><SubFmlyCd>CHRG</SubFmlyCd></Fmly></Domn></BkTxCd>
                <NtryDtls><TxDtls><RmtInf><Ustrd>Kuutasu</Ustrd></RmtInf></TxDtls></NtryDtls>
              </Ntry>
              <Ntry>
                <Amt Ccy="EUR">99.00</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>PDNG</Sts>
                <BookgDt><Dt>2026-11-30</Dt></BookgDt><AcctSvcrRef>A4</AcctSvcrRef>
              </Ntry>
            </Stmt>
          </BkToCstmrStmt>
        </Document>
        """;

    // LHV „XML (uus)“ (camt.053.001.08): nimi Pty all, staatus koodina.
    const string V08 = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.08">
          <BkToCstmrStmt><Stmt>
            <Acct><Id><IBAN>EE387700771000000001</IBAN></Id></Acct>
            <Ntry>
              <Amt Ccy="EUR">300.00</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts><Cd>BOOK</Cd></Sts>
              <BookgDt><Dt>2026-12-12</Dt></BookgDt><AcctSvcrRef>B1</AcctSvcrRef>
              <NtryDtls><TxDtls>
                <RltdPties><Cdtr><Pty><Nm>MAKSU- JA TOLLIAMET</Nm></Pty></Cdtr><CdtrAcct><Id><IBAN>EE777700771003813400</IBAN></Id></CdtrAcct></RltdPties>
                <RmtInf><Strd><CdtrRefInf><Ref>14827363</Ref></CdtrRefInf></Strd></RmtInf>
              </TxDtls></NtryDtls>
            </Ntry>
          </Stmt></BkToCstmrStmt>
        </Document>
        """;

    static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s.Trim());

    [Fact]
    public void Reads_v02_entries_with_sign_party_and_reference()
    {
        var rows = Camt053Reader.Read(Bytes(V02));

        Assert.Equal(3, rows.Count);                                   // PDNG jääb välja
        var sale = rows[0];
        Assert.Equal("EE387700771000000001", sale.AccountIban);       // tühikud eemaldatud
        Assert.Equal(1860m, sale.Amount);
        Assert.Equal("KLIENT NÄIDE OÜ", sale.CounterpartyName);
        Assert.Equal("Arve B-2026-014", sale.Description);
        Assert.Equal(-1240m, rows[1].Amount);
        Assert.Equal("1234561", rows[1].Reference);
        Assert.Equal("EE331010220000000003", rows[1].CounterpartyIban);
        Assert.Equal("ACMT/MDOP/CHRG", rows[2].BankCode);
        Assert.Equal("A3", rows[2].BankRef);
    }

    [Fact]
    public void Reads_v08_party_names()
    {
        var row = Assert.Single(Camt053Reader.Read(Bytes(V08)));
        Assert.Equal("MAKSU- JA TOLLIAMET", row.CounterpartyName);
        Assert.Equal(-300m, row.Amount);
        Assert.True(BankMatcher.IsTaxAuthority(row));
    }

    [Fact]
    public void Rejects_other_xml_and_dtd()
    {
        Assert.False(Camt053Reader.LooksLikeCamt053(Bytes("<Invoice/>")));
        Assert.Throws<FormatException>(() => Camt053Reader.Read(Bytes("<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><Document>&e;</Document>")));
        Assert.Throws<FormatException>(() => Camt053Reader.Read(Bytes("<Document><Other/></Document>")));
    }
}

public class BankMatcherTests
{
    static readonly Guid Buy = Guid.NewGuid(), Buy2 = Guid.NewGuid(), Sale = Guid.NewGuid();
    static readonly MatchCandidate[] Invoices =
    [
        new(Buy, InvoiceDirection.Purchase, "Tarnija Näide AS", "2026-118", new DateOnly(2026, 11, 5), 1240m, 1240m, "EUR"),
        new(Buy2, InvoiceDirection.Purchase, "Bolt Operations OÜ", "BOLT-77812", new DateOnly(2026, 11, 3), 12.40m, 12.40m, "EUR"),
        new(Sale, InvoiceDirection.Sale, "Klient Näide OÜ", "B-2026-014", new DateOnly(2026, 11, 20), 1860m, 1860m, "EUR"),
    ];
    static readonly MatchPerson Kert = new(Guid.NewGuid(), "Kert Treikelder", "EE001", IsOwner: true);

    static BankEntry Row(decimal amount, string? name = null, string? text = null, string? iban = null, string? code = null, int day = 12) =>
        new("EE38", new DateOnly(2026, 11, day), amount, "EUR", name, iban, null, text, Guid.NewGuid().ToString(), code);

    static BankSuggestion Suggest(BankEntry e) => BankMatcher.Suggest(e, Invoices, [Kert], ["EE38", "EE99"], "Bilderman grupp OÜ");

    [Fact]
    public void Matches_purchase_by_amount_and_name_ignoring_case_and_diacritics()
    {
        var s = Suggest(Row(-1240m, "TARNIJA NAIDE AS"));
        Assert.Equal(BankKind.PurchaseInvoice, s.Kind);
        Assert.Equal(Buy, s.DocumentId);
        Assert.True(s.Certain);
    }

    [Fact]
    public void Matches_card_payment_by_merchant_in_text_and_sale_by_number()
    {
        Assert.Equal(Buy2, Suggest(Row(-12.40m, text: "(..4411) 2026-11-03 BOLT.EU/O/2611 Tallinn")).DocumentId);
        var sale = Suggest(Row(1860m, "Some Other Payer", "arve B-2026-014", day: 25));
        Assert.Equal((BankKind.SalesInvoice, Sale), (sale.Kind, sale.DocumentId));
    }

    [Fact]
    public void Same_amount_without_name_or_number_is_not_linked()
    {
        var s = Suggest(Row(-1240m, "Keegi Teine OÜ"));
        Assert.Equal(BankKind.Unexplained, s.Kind);
        Assert.Null(s.DocumentId);
    }

    [Fact]
    public void Payment_far_from_invoice_date_is_not_linked() =>
        Assert.Null(Suggest(Row(-1240m, "Tarnija Näide AS") with { BookingDate = new DateOnly(2027, 6, 1) }).DocumentId);

    [Fact]
    public void Recognizes_tax_fees_own_accounts_and_people()
    {
        Assert.Equal(BankKind.TaxPayment, Suggest(Row(-300m, "Maksu- ja Tolliamet")).Kind);
        Assert.Equal(BankKind.BankFee, Suggest(Row(-2.5m, text: "Kuutasu", code: "ACMT/MDOP/CHRG")).Kind);
        var interest = Suggest(Row(1.37m, text: "Intress 11.2026"));
        Assert.Equal((BankKind.Interest, true), (interest.Kind, interest.Certain));
        Assert.Equal(BankKind.OwnTransfer, Suggest(Row(-500m, "Bilderman grupp OÜ", iban: "EE99")).Kind);
        Assert.Equal(BankKind.OwnTransfer, Suggest(Row(-500m, "BILDERMAN GRUPP OU")).Kind);

        var salary = Suggest(Row(-1657.84m, "KERT TREIKELDER"));
        Assert.Equal((BankKind.Unexplained, Kert.Id), (salary.Kind, salary.PersonId));     // palk? dividend? – küsib
        Assert.Equal(BankKind.OwnerAccount, Suggest(Row(1000m, "Kert Treikelder", iban: "EE001")).Kind);
    }

    [Fact]
    public void Payment_to_person_with_invoice_amount_suggests_reimbursement()
    {
        var s = Suggest(Row(-12.40m, "Kert Treikelder", day: 10));
        Assert.Equal((BankKind.ExpenseReimbursement, Buy2, Kert.Id), (s.Kind, s.DocumentId, s.PersonId));
        Assert.False(s.Certain);
    }

    [Fact]
    public void Two_equal_candidates_are_flagged()
    {
        var twins = new[]
        {
            new MatchCandidate(Guid.NewGuid(), InvoiceDirection.Purchase, "Telia Eesti AS", null, new DateOnly(2026, 11, 1), 30m, 30m, "EUR"),
            new MatchCandidate(Guid.NewGuid(), InvoiceDirection.Purchase, "Telia Eesti AS", null, new DateOnly(2026, 11, 2), 30m, 30m, "EUR"),
        };
        var s = BankMatcher.Suggest(Row(-30m, "TELIA EESTI AS"), twins, [], [], "Bilderman grupp OÜ");
        Assert.False(s.Certain);
        Assert.Contains("vali õige", s.Reason);
    }
}
