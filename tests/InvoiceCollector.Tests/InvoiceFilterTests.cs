using static InvoiceCollector.Tests.TestData;

namespace InvoiceCollector.Tests;

public class InvoiceFilterTests
{
    static FilterDecision Decide(InvoiceExtraction doc, string received = "2026-11-20T10:00:00+02:00") =>
        InvoiceFilter.Decide(doc, Mail(received: received), Us, November);

    [Fact]
    public void Our_invoice_by_reg_code_is_included() =>
        Assert.Equal(Decision.Include, Decide(Invoice()).Decision);

    [Theory]
    [InlineData("Bilderman grupp OÜ")]
    [InlineData("BILDERMAN GRUPP O.Ü.")]
    [InlineData("Bilderman Grupp osaühing")]
    [InlineData("  bilderman   grupp oü ")]
    public void Our_name_variants_match_when_reg_code_is_missing(string name) =>
        Assert.Equal(Decision.Include, Decide(Invoice(buyerName: name, buyerRegCode: null)).Decision);

    [Fact]
    public void Reg_code_decides_even_if_name_looks_like_ours()
    {
        // Sama nimi, aga teine registrikood → ei ole meie (võltsing või näpuviga – igal juhul mitte meie kulu).
        var doc = Invoice(buyerName: "Bilderman grupp OÜ", buyerRegCode: "12345678");

        Assert.Equal(Decision.Skip, Decide(doc).Decision);
    }

    [Fact]
    public void Similar_company_name_is_not_us()
    {
        var doc = Invoice(buyerName: "Bildermann Ehitus OÜ", buyerRegCode: null);

        Assert.Equal(Decision.Skip, Decide(doc).Decision);
    }

    [Fact]
    public void Private_person_invoice_is_skipped() =>
        Assert.Equal(Decision.Skip, Decide(Invoice(buyerName: "Kert Treikelder", buyerRegCode: null)).Decision);

    [Theory]
    [InlineData(DocumentType.Quote)]
    [InlineData(DocumentType.PaymentReminder)]
    [InlineData(DocumentType.Other)]
    public void Non_accounting_documents_are_skipped(DocumentType type) =>
        Assert.Equal(Decision.Skip, Decide(Invoice(type: type)).Decision);

    [Theory]
    [InlineData(DocumentType.CreditNote)]
    [InlineData(DocumentType.Receipt)]
    public void Credit_notes_and_receipts_are_included(DocumentType type) =>
        Assert.Equal(Decision.Include, Decide(Invoice(type: type)).Decision);

    [Fact]
    public void Invoice_date_decides_the_period_not_the_received_date()
    {
        // Oktoobri arve, mis saabus novembris → kuulub oktoobrisse.
        var doc = Invoice(date: "2026-10-28");

        var decision = Decide(doc, received: "2026-11-02T09:00:00+02:00");

        Assert.Equal(Decision.Skip, decision.Decision);
        Assert.Contains("2026-10-28", decision.Reason);
    }

    [Fact]
    public void Missing_invoice_date_falls_back_to_received_date_and_asks_for_review()
    {
        var decision = Decide(Invoice(date: null), received: "2026-11-15T09:00:00+02:00");

        Assert.Equal(Decision.Review, decision.Decision);
    }

    [Fact]
    public void Unknown_buyer_needs_review() =>
        Assert.Equal(Decision.Review, Decide(Invoice(buyerName: null, buyerRegCode: null)).Decision);

    [Fact]
    public void Missing_total_needs_review() =>
        Assert.Equal(Decision.Review, Decide(Invoice(total: null)).Decision);

    // ── müügiarved ──────────────────────────────────────────────────────────

    static InvoiceExtraction Sale(string? date = "2026-11-20", decimal? total = 1860m, string? number = "B-2026-014") =>
        Invoice(supplier: "Bilderman grupp OÜ", buyerName: "Klient Näide OÜ", buyerRegCode: "10000008", date: date, total: total, number: number)
            .WithSupplierRegCode("14827364");

    [Fact]
    public void Our_own_invoice_to_a_client_is_a_sale()
    {
        var decision = Decide(Sale());

        Assert.Equal(Decision.Include, decision.Decision);
        Assert.Equal(InvoiceDirection.Sale, decision.Direction);
    }

    [Fact]
    public void Purchase_is_still_a_purchase() =>
        Assert.Equal(InvoiceDirection.Purchase, Decide(Invoice()).Direction);

    [Fact]
    public void Sale_from_another_month_is_skipped() =>
        Assert.Equal(Decision.Skip, Decide(Sale(date: "2026-12-01")).Decision);

    [Fact]
    public void Sale_without_number_needs_review() =>
        Assert.Equal(Decision.Review, Decide(Sale(number: null)).Decision);

    [Fact]
    public void Similar_seller_name_with_other_reg_code_is_not_our_sale()
    {
        var doc = Invoice(supplier: "Bilderman grupp OÜ").WithSupplierRegCode("12345678");

        Assert.Equal(InvoiceDirection.Purchase, Decide(doc).Direction);
    }
}

static class ExtractionTestExtensions
{
    public static InvoiceExtraction WithSupplierRegCode(this InvoiceExtraction x, string regCode)
    {
        x.SupplierRegCode = regCode;
        return x;
    }
}
