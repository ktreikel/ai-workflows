using System.Text;
using InvoiceCollector.EInvoice;
using static InvoiceCollector.Tests.TestData;

namespace InvoiceCollector.Tests;

public class EInvoiceReaderTests
{
    static readonly string UblFile = Path.Combine(AppContext.BaseDirectory, "evals", "invoices", "e-arve-ubl.xml");
    static byte[] B(string xml) => Encoding.UTF8.GetBytes(xml);

    [Fact]
    public void Reads_ubl_invoice_exactly()
    {
        var result = EInvoiceReader.TryRead(File.ReadAllBytes(UblFile))!;
        var x = result.Data;

        Assert.Equal("e-arve (UBL)", result.Format);
        Assert.Equal(DocumentType.Invoice, x.DocumentType);
        Assert.Equal("Sideteenus Näide AS", x.SupplierName);
        Assert.Equal("10000009", x.SupplierRegCode);
        Assert.Equal("EE100000009", x.SupplierVatNumber);
        Assert.Equal("EE", x.SupplierCountry);
        Assert.Equal("14827364", x.BuyerRegCode);
        Assert.Equal("E-2026-1105", x.InvoiceNumber);
        Assert.Equal("2026-11-04", x.InvoiceDate);
        Assert.Equal((25.00m, 6.00m, 31.00m), (x.NetAmount, x.VatAmount, x.TotalAmount));
        Assert.False(x.ReverseChargeMentioned);
    }

    [Fact]
    public void Ubl_credit_note_amounts_become_negative()
    {
        const string xml = """
            <CreditNote xmlns="urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"
                        xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                        xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              <cbc:ID>K-1</cbc:ID><cbc:IssueDate>2026-11-19</cbc:IssueDate><cbc:DocumentCurrencyCode>EUR</cbc:DocumentCurrencyCode>
              <cac:AccountingSupplierParty><cac:Party><cac:PartyLegalEntity><cbc:RegistrationName>Zone Näide OÜ</cbc:RegistrationName><cbc:CompanyID>10000010</cbc:CompanyID></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty>
              <cac:TaxTotal><cbc:TaxAmount currencyID="EUR">28.66</cbc:TaxAmount></cac:TaxTotal>
              <cac:LegalMonetaryTotal><cbc:TaxExclusiveAmount currencyID="EUR">119.40</cbc:TaxExclusiveAmount><cbc:TaxInclusiveAmount currencyID="EUR">148.06</cbc:TaxInclusiveAmount></cac:LegalMonetaryTotal>
            </CreditNote>
            """;

        var x = EInvoiceReader.TryRead(B(xml))!.Data;

        Assert.Equal(DocumentType.CreditNote, x.DocumentType);
        Assert.Equal((-119.40m, -28.66m, -148.06m), (x.NetAmount, x.VatAmount, x.TotalAmount));
    }

    [Fact]
    public void Reads_cii_factur_x_with_reverse_charge()
    {
        const string xml = """
            <rsm:CrossIndustryInvoice xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"
                xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100"
                xmlns:udt="urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100">
              <rsm:ExchangedDocument><ram:ID>RE-4711</ram:ID><ram:TypeCode>380</ram:TypeCode>
                <ram:IssueDateTime><udt:DateTimeString format="102">20261109</udt:DateTimeString></ram:IssueDateTime></rsm:ExchangedDocument>
              <rsm:SupplyChainTradeTransaction>
                <ram:ApplicableHeaderTradeAgreement>
                  <ram:SellerTradeParty><ram:Name>Software Beispiel GmbH</ram:Name>
                    <ram:PostalTradeAddress><ram:CountryID>DE</ram:CountryID></ram:PostalTradeAddress>
                    <ram:SpecifiedTaxRegistration><ram:ID schemeID="VA">DE123456789</ram:ID></ram:SpecifiedTaxRegistration></ram:SellerTradeParty>
                  <ram:BuyerTradeParty><ram:Name>Bilderman grupp OÜ</ram:Name><ram:SpecifiedLegalOrganization><ram:ID>14827364</ram:ID></ram:SpecifiedLegalOrganization></ram:BuyerTradeParty>
                </ram:ApplicableHeaderTradeAgreement>
                <ram:ApplicableHeaderTradeSettlement><ram:InvoiceCurrencyCode>EUR</ram:InvoiceCurrencyCode>
                  <ram:ApplicableTradeTax><ram:CategoryCode>AE</ram:CategoryCode></ram:ApplicableTradeTax>
                  <ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                    <ram:TaxBasisTotalAmount>89.00</ram:TaxBasisTotalAmount><ram:TaxTotalAmount currencyID="EUR">0.00</ram:TaxTotalAmount>
                    <ram:GrandTotalAmount>89.00</ram:GrandTotalAmount></ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                </ram:ApplicableHeaderTradeSettlement>
              </rsm:SupplyChainTradeTransaction>
            </rsm:CrossIndustryInvoice>
            """;

        var result = EInvoiceReader.TryRead(B(xml))!;
        var x = result.Data;

        Assert.Equal("e-arve (CII)", result.Format);
        Assert.Equal("2026-11-09", x.InvoiceDate);
        Assert.Equal("DE", x.SupplierCountry);
        Assert.Equal("DE123456789", x.SupplierVatNumber);
        Assert.True(x.ReverseChargeMentioned);
        Assert.Equal(VatTreatment.EuReverseCharge, VatClassifier.Classify(x).Treatment);   // samad reeglid kui AI loetud arvel
    }

    [Fact]
    public void Reads_estonian_e_invoice()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <E_Invoice>
              <Header><Date>2026-11-02</Date><FileId>1</FileId><Version>1.2</Version></Header>
              <Invoice invoiceId="20261050551311" regNumber="14827364" sellerRegnumber="10234957">
                <InvoiceParties>
                  <SellerParty><Name>Telia Näide AS</Name><RegNumber>10234957</RegNumber><VATRegNumber>EE100000011</VATRegNumber>
                    <ContactData><LegalAddress><PostalAddress1>Mustamäe tee 3</PostalAddress1><City>Tallinn</City><Country>Eesti</Country></LegalAddress></ContactData></SellerParty>
                  <BuyerParty><Name>Bilderman grupp OÜ</Name><RegNumber>14827364</RegNumber></BuyerParty>
                </InvoiceParties>
                <InvoiceInformation><Type type="DEB"/><DocumentName>Arve</DocumentName><InvoiceNumber>20261050551311</InvoiceNumber><InvoiceDate>2026-10-31</InvoiceDate></InvoiceInformation>
                <InvoiceSumGroup><InvoiceSum>20.00</InvoiceSum><TotalVATSum>4.80</TotalVATSum><TotalSum>24.80</TotalSum><Currency>EUR</Currency></InvoiceSumGroup>
              </Invoice>
            </E_Invoice>
            """;

        var x = EInvoiceReader.TryRead(B(xml))!.Data;

        Assert.Equal("Telia Näide AS", x.SupplierName);
        Assert.Equal("EE", x.SupplierCountry);              // „Eesti“ → EE
        Assert.Equal("2026-10-31", x.InvoiceDate);
        Assert.Equal(24.80m, x.TotalAmount);
        Assert.Equal(VatTreatment.DomesticInputVat, VatClassifier.Classify(x).Treatment);
    }

    [Theory]
    [InlineData("<html><body>tere</body></html>")]
    [InlineData("<Invoice><ID>1</ID></Invoice>")]          // nimeruumita – ei ole UBL
    [InlineData("pole xml üldse")]
    public void Unknown_xml_is_not_an_e_invoice(string xml) =>
        Assert.Null(EInvoiceReader.TryRead(B(xml)));

    [Fact]
    public void Dtd_is_refused_xxe_protection()
    {
        const string xml = """
            <?xml version="1.0"?>
            <!DOCTYPE x [ <!ENTITY e SYSTEM "file:///etc/passwd"> ]>
            <E_Invoice><Invoice><InvoiceSumGroup><TotalSum>&e;</TotalSum></InvoiceSumGroup></Invoice></E_Invoice>
            """;

        Assert.Null(EInvoiceReader.TryRead(B(xml)));
    }
}

public class EInvoiceFirstExtractorTests
{
    sealed class CountingAi : IInvoiceExtractor
    {
        public int Calls;
        public Task<ExtractionOutcome> ExtractAsync(MailAttachment document, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new ExtractionOutcome(Invoice(), new TokenUsage(1000, 100), TimeSpan.Zero, "ai"));
        }
    }

    [Fact]
    public async Task E_invoice_xml_needs_no_ai()
    {
        var ai = new CountingAi();
        var extractor = new EInvoiceFirstExtractor(() => ai);
        var xml = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "evals", "invoices", "e-arve-ubl.xml"));

        var outcome = await extractor.ExtractAsync(Mail("e-arve.xml", data: xml));

        Assert.Equal(0, ai.Calls);
        Assert.Equal("e-arve (UBL)", outcome.Model);
        Assert.Equal(TokenUsage.Zero, outcome.Usage);
    }

    [Fact]
    public async Task Pdf_without_embedded_xml_goes_to_ai()
    {
        var ai = new CountingAi();
        var pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "evals", "invoices", "arve-tarnija.pdf"));

        var outcome = await new EInvoiceFirstExtractor(() => ai).ExtractAsync(Mail("arve.pdf", data: pdf));

        Assert.Equal(1, ai.Calls);
        Assert.Equal("ai", outcome.Model);
    }

    [Fact]
    public async Task Unknown_xml_is_an_error_not_an_ai_call()
    {
        var ai = new CountingAi();

        await Assert.ThrowsAsync<InvoiceExtractionException>(() =>
            new EInvoiceFirstExtractor(() => ai).ExtractAsync(Mail("tellimus.xml", data: "<order/>"u8.ToArray())));
        Assert.Equal(0, ai.Calls);
    }
}

public class SupplyDateAndLinesTests
{
    static byte[] B(string xml) => System.Text.Encoding.UTF8.GetBytes(xml);

    const string TwoRates = """
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                 xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                 xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
          <cbc:ID>H-77</cbc:ID><cbc:IssueDate>2026-12-02</cbc:IssueDate><cbc:DocumentCurrencyCode>EUR</cbc:DocumentCurrencyCode>
          <cac:InvoicePeriod><cbc:StartDate>2026-11-01</cbc:StartDate><cbc:EndDate>2026-11-30</cbc:EndDate></cac:InvoicePeriod>
          <cac:AccountingSupplierParty><cac:Party><cac:PartyLegalEntity><cbc:RegistrationName>Hotell Näide OÜ</cbc:RegistrationName><cbc:CompanyID>10000011</cbc:CompanyID></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty>
          <cac:TaxTotal><cbc:TaxAmount currencyID="EUR">33.00</cbc:TaxAmount>
            <cac:TaxSubtotal><cbc:TaxableAmount currencyID="EUR">100.00</cbc:TaxableAmount><cbc:TaxAmount currencyID="EUR">24.00</cbc:TaxAmount><cac:TaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>24</cbc:Percent></cac:TaxCategory></cac:TaxSubtotal>
            <cac:TaxSubtotal><cbc:TaxableAmount currencyID="EUR">100.00</cbc:TaxableAmount><cbc:TaxAmount currencyID="EUR">9.00</cbc:TaxAmount><cac:TaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>9</cbc:Percent></cac:TaxCategory></cac:TaxSubtotal>
          </cac:TaxTotal>
          <cac:LegalMonetaryTotal><cbc:TaxExclusiveAmount currencyID="EUR">200.00</cbc:TaxExclusiveAmount><cbc:TaxInclusiveAmount currencyID="EUR">233.00</cbc:TaxInclusiveAmount></cac:LegalMonetaryTotal>
        </Invoice>
        """;

    [Fact]
    public void Ubl_period_end_is_supply_date_and_vat_rates_become_lines()
    {
        var x = EInvoiceReader.TryRead(B(TwoRates))!.Data;

        Assert.Equal("2026-11-30", x.SupplyDate);
        Assert.Equal([new VatRateLine(24m, 100m, 24m), new VatRateLine(9m, 100m, 9m)], x.VatLines);
    }

    [Fact]
    public void Single_rate_gives_no_lines()
    {
        var x = EInvoiceReader.TryRead(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "evals", "invoices", "e-arve-ubl.xml")))!.Data;
        Assert.Empty(x.VatLines);
    }

    [Fact]
    public void Vat_lines_are_not_part_of_the_model_schema()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Anthropic.Helpers.StructuredOutput.CreateJsonFormat<InvoiceExtraction>().Schema);
        Assert.DoesNotContain("vatLines", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("supplyDate", json);
    }
}

public class TaxPointTests
{
    static readonly DateOnly Dec2 = new(2026, 12, 2);

    [Fact]
    public void Supply_date_decides_the_month()
    {
        var tp = TaxPoint.For(purchase: true, Dec2, new DateOnly(2026, 11, 30), received: Dec2, receivedFromMail: true);
        Assert.Equal(new DateOnly(2026, 11, 30), tp.Date);
        Assert.Contains("käibe kuupäev", tp.Reason);
    }

    [Fact]
    public void Without_supply_date_invoice_date_is_used()
    {
        Assert.Equal(Dec2, TaxPoint.For(false, Dec2, null, Dec2, false).Date);
    }

    [Fact]
    public void Purchase_invoice_received_after_kmd_deadline_goes_to_receipt_month()
    {
        // Novembri teenus, arve saabus postiga 22. detsembril – novembri KMD (tähtaeg 20.12) oli juba esitatud.
        var received = new DateOnly(2026, 12, 22);
        var tp = TaxPoint.For(true, new DateOnly(2026, 11, 28), null, received, receivedFromMail: true);
        Assert.Equal(received, tp.Date);
        Assert.Contains("§ 31 lg 9", tp.Reason);

        // Käsitsi üles laaditud fail: üleslaadimise päev pole saabumise päev – ei nihuta.
        Assert.Equal(new DateOnly(2026, 11, 28), TaxPoint.For(true, new DateOnly(2026, 11, 28), null, received, receivedFromMail: false).Date);
        // Müügiarvet saabumine ei mõjuta.
        Assert.Equal(new DateOnly(2026, 11, 28), TaxPoint.For(false, new DateOnly(2026, 11, 28), null, received, receivedFromMail: true).Date);
    }
}
