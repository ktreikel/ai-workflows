using System.Text;
using static InvoiceCollector.Tests.TestData;

namespace InvoiceCollector.Tests;

public class VatClassifierTests
{
    static InvoiceExtraction Foreign(string? country, decimal vat, string? vatNumber = null, string currency = "EUR", bool reverseNote = true) => new()
    {
        DocumentType = DocumentType.Invoice,
        SupplierName = "Software Example Ltd",
        SupplierCountry = country,
        SupplierVatNumber = vatNumber,
        InvoiceDate = "2026-11-09",
        Currency = currency,
        NetAmount = 89m,
        VatAmount = vat,
        TotalAmount = 89m + vat,
        ReverseChargeMentioned = reverseNote,
    };

    [Fact]
    public void Estonian_invoice_with_vat_is_input_vat()
    {
        var line = VatClassifier.Classify(Invoice(total: 1240m));

        Assert.Equal(VatTreatment.DomesticInputVat, line.Treatment);
        Assert.Equal(240m, line.InputVat);
        Assert.Null(line.ReverseChargeVat);
        Assert.False(line.NeedsAttention);
    }

    [Fact]
    public void Credit_note_reduces_input_vat() =>
        Assert.Equal(-24m, VatClassifier.Classify(Invoice(type: DocumentType.CreditNote, total: -124m)).InputVat);

    [Fact]
    public void Estonian_invoice_without_vat_has_nothing_to_declare()
    {
        var x = Invoice();
        x.VatAmount = 0;
        x.NetAmount = x.TotalAmount;

        Assert.Equal(VatTreatment.NoVat, VatClassifier.Classify(x).Treatment);
    }

    [Fact]
    public void Eu_supplier_without_vat_is_reverse_charge_at_24_percent()
    {
        var line = VatClassifier.Classify(Foreign("IE", vat: 0));

        Assert.Equal(VatTreatment.EuReverseCharge, line.Treatment);
        Assert.Equal(21.36m, line.ReverseChargeVat);  // 89 × 24%
        Assert.Equal(21.36m, line.InputVat);           // sama summa arvatakse maha
        Assert.False(line.NeedsAttention);
    }

    [Fact]
    public void Reverse_charge_uses_22_percent_before_july_2025()
    {
        var x = Foreign("IE", vat: 0);
        x.InvoiceDate = "2025-06-30";

        Assert.Equal(19.58m, VatClassifier.Classify(x).ReverseChargeVat); // 89 × 22%
    }

    [Fact]
    public void Non_eu_service_in_usd_is_reverse_charge_but_needs_conversion()
    {
        var line = VatClassifier.Classify(Foreign("US", vat: 0, currency: "USD"));

        Assert.Equal(VatTreatment.NonEuReverseCharge, line.Treatment);
        Assert.True(line.NeedsAttention);
        Assert.Contains("eurodeks", line.Explanation);
    }

    [Fact]
    public void Foreign_vat_is_not_deductible()
    {
        var line = VatClassifier.Classify(Foreign("DE", vat: 16.91m, reverseNote: false));

        Assert.Equal(VatTreatment.ForeignVatCharged, line.Treatment);
        Assert.Null(line.InputVat);
        Assert.True(line.NeedsAttention);
    }

    [Theory]
    [InlineData("IE1234567X", "IE")]
    [InlineData("EL123456789", "GR")]   // Kreeka KMKR algab EL-iga
    [InlineData("ee100000001", "EE")]
    public void Country_falls_back_to_vat_number_prefix(string vatNumber, string expected) =>
        Assert.Equal(expected, VatClassifier.Country(Foreign(null, 0, vatNumber)));

    [Theory]
    [InlineData("Estonia")]   // mudel ei järginud reeglit → ei arva
    [InlineData(null)]
    public void Unknown_country_needs_attention(string? country)
    {
        var line = VatClassifier.Classify(Foreign(country, vat: 0));

        Assert.Equal(VatTreatment.Unknown, line.Treatment);
        Assert.True(line.NeedsAttention);
    }

    [Fact]
    public void Missing_vat_amount_is_derived_from_net_and_total()
    {
        var x = Invoice(total: 124m);
        x.VatAmount = null;

        Assert.Equal(VatTreatment.DomesticInputVat, VatClassifier.Classify(x).Treatment);
    }

    [Fact]
    public void Summary_groups_by_treatment_and_currency()
    {
        var docs = new[] { Invoice(total: 124m), Invoice(total: 248m), Foreign("IE", 0), Foreign("US", 0, currency: "USD") };

        var summary = VatClassifier.Summarize(docs.Select(d => (d, VatClassifier.Classify(d))));

        var domestic = summary.Single(s => s.Treatment == VatTreatment.DomesticInputVat);
        Assert.Equal((2, 300m, 72m), (domestic.Count, domestic.Net, domestic.InputVat));
        Assert.Equal(3, summary.Count);
    }
}

public class SaleVatTests
{
    [Fact]
    public void Sale_with_vat_has_output_vat()
    {
        var line = VatClassifier.Classify(Invoice(total: 1860m), InvoiceDirection.Sale);

        Assert.Equal(VatTreatment.SaleWithVat, line.Treatment);
        Assert.Equal(360m, line.OutputVat);
        Assert.Null(line.InputVat);
        Assert.False(line.NeedsAttention);
    }

    [Fact]
    public void Sale_without_vat_needs_attention()
    {
        var x = Invoice(total: 1500m);
        x.VatAmount = 0;
        x.NetAmount = 1500m;

        var line = VatClassifier.Classify(x, InvoiceDirection.Sale);

        Assert.Equal(VatTreatment.SaleWithoutVat, line.Treatment);
        Assert.True(line.NeedsAttention);
    }
}

public class VatCsvTests
{
    static string Csv(params (InvoiceExtraction, string)[] rows)
    {
        var bytes = VatCsv.Build(rows.Select(r => (r.Item1, VatClassifier.Classify(r.Item1), r.Item2)));
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]); // BOM, et Excel loeks täpitähed õigesti
        return Encoding.UTF8.GetString(bytes[3..]);
    }

    [Fact]
    public void Uses_semicolons_and_decimal_comma()
    {
        var lines = Csv((Invoice(total: 1240m), "a.pdf")).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.StartsWith("Liik;Kuupäev;Tarnija;Ostja;", lines[0]);
        Assert.StartsWith("Ost;", lines[1]);
        Assert.Contains(";1000,00;240,00;1240,00;", lines[1]);
        Assert.EndsWith(";a.pdf", lines[1]);
    }

    [Fact]
    public void Quotes_fields_with_separators_and_neutralizes_formulas()
    {
        var x = Invoice(supplier: "Puit; Saag \"Parim\" OÜ");
        var y = Invoice(supplier: "=HYPERLINK(\"http://naide\")");

        var csv = Csv((x, "x.pdf"), (y, "y.pdf"));

        Assert.Contains(";\"Puit; Saag \"\"Parim\"\" OÜ\";", csv);
        Assert.Contains(";\"'=HYPERLINK(\"\"http://naide\"\")\";", csv);
    }
}
