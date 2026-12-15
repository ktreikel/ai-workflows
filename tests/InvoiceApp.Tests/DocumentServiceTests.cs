using InvoiceApp.Data;
using InvoiceApp.Services;
using Microsoft.EntityFrameworkCore;
using static InvoiceApp.Tests.TestHost;

namespace InvoiceApp.Tests;

public class DocumentServiceTests
{
    [Fact]
    public async Task Upload_stores_file_and_queues_for_reading()
    {
        using var host = new TestHost();

        var result = await host.Documents.UploadAsync(Bilderman.Id, "arve.pdf", Pdf("a"), DocumentSource.Upload);

        Assert.False(result.Duplicate);
        Assert.Equal(DocumentStatus.Processing, result.Document.Status);
        Assert.Equal(Pdf("a"), await host.Documents.ReadPdfAsync(Bilderman.Id, result.Document.Id));
    }

    [Fact]
    public async Task Same_file_twice_is_a_duplicate()
    {
        using var host = new TestHost();
        await host.Documents.UploadAsync(Bilderman.Id, "arve.pdf", Pdf("a"), DocumentSource.Upload);

        var again = await host.Documents.UploadAsync(Bilderman.Id, "arve (1).pdf", Pdf("a"), DocumentSource.Upload);

        Assert.True(again.Duplicate);
    }

    [Fact]
    public async Task Non_pdf_is_refused()
    {
        using var host = new TestHost();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Documents.UploadAsync(Bilderman.Id, "pilt.pdf", "GIF89a"u8.ToArray(), DocumentSource.Upload));
    }

    [Fact]
    public async Task Other_organization_cannot_see_document()
    {
        using var host = new TestHost();
        var doc = (await host.Documents.UploadAsync(Bilderman.Id, "arve.pdf", Pdf("a"), DocumentSource.Upload)).Document;

        Assert.Null(await host.Documents.GetAsync(Other.Id, doc.Id));
        Assert.Null(await host.Documents.ReadPdfAsync(Other.Id, doc.Id));
        Assert.Null(await host.Documents.SaveAsync(Other.Id, doc.Id, new InvoiceData(), InvoiceDirection.Sale));
        Assert.False(await host.Documents.DeleteAsync(Other.Id, doc.Id));
        Assert.Empty(await host.Documents.ListOpenAsync(Other.Id));
    }

    [Fact]
    public async Task Processing_reads_data_and_code_decides_purchase()
    {
        using var host = new TestHost();

        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());

        Assert.Equal(DocumentStatus.NeedsReview, doc.Status);   // inimene kinnitab alati
        Assert.Equal(InvoiceDirection.Purchase, doc.Direction);
        Assert.Equal(new DateOnly(2026, 11, 5), doc.AccountingDate);
        Assert.Equal(1240m, doc.Data.TotalAmount);
        Assert.Equal(1700, doc.InputTokens + doc.OutputTokens);
        Assert.Contains("\"invoiceNumber\":\"2026-118\"", doc.ExtractedJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Our_own_invoice_is_recognized_as_sale()
    {
        using var host = new TestHost();

        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "muuk.pdf", Invoices.Sale());

        Assert.Equal(InvoiceDirection.Sale, doc.Direction);
        Assert.Equal("Klient Näide OÜ", doc.Counterparty());
    }

    [Fact]
    public async Task Direction_depends_on_the_organization()
    {
        // Sama arve: Bildermanile ost. Teisele firmale pole see ei ost ega müük → kõrvale.
        using var host = new TestHost();

        var doc = await host.UploadAndProcessAsync(Other.Id, "ost.pdf", Invoices.Purchase());

        Assert.Equal(DocumentStatus.Rejected, doc.Status);
    }

    [Fact]
    public async Task Unreadable_pdf_fails_with_reason_and_can_be_retried()
    {
        using var host = new TestHost();
        var upload = await host.Documents.UploadAsync(Bilderman.Id, "katki.pdf", Pdf("x"), DocumentSource.Upload);

        await host.Processor.ProcessAsync(upload.Document.Id);
        var failed = await host.Documents.GetAsync(Bilderman.Id, upload.Document.Id);
        Assert.Equal(DocumentStatus.Failed, failed!.Status);
        Assert.Contains("loetamatu", failed.StatusReason);

        host.Extractor.Next["katki.pdf"] = Invoices.Purchase();
        await host.Documents.ReprocessAsync(Bilderman.Id, upload.Document.Id);
        await host.Processor.ProcessAsync(upload.Document.Id);
        Assert.Equal(DocumentStatus.NeedsReview, (await host.Documents.GetAsync(Bilderman.Id, upload.Document.Id))!.Status);
    }

    [Fact]
    public async Task Correction_moves_document_to_the_right_month()
    {
        using var host = new TestHost();
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());

        var corrected = doc.Data.Clone();
        corrected.InvoiceDate = new DateOnly(2026, 10, 31);
        await host.Documents.SaveAsync(Bilderman.Id, doc.Id, corrected, InvoiceDirection.Purchase);

        Assert.Empty(await host.Documents.ListAsync(Bilderman.Id, Period.Month(2026, 11)));
        Assert.Single(await host.Documents.ListAsync(Bilderman.Id, Period.Month(2026, 10)));
    }

    [Fact]
    public async Task Confirmed_document_cannot_be_deleted()
    {
        using var host = new TestHost();
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());
        await host.Documents.ConfirmAsync(Bilderman.Id, doc.Id);

        Assert.False(await host.Documents.DeleteAsync(Bilderman.Id, doc.Id));
    }
}

public class MonthReportTests
{
    [Fact]
    public async Task Vat_estimate_uses_only_confirmed_documents()
    {
        using var host = new TestHost();
        var sale = await host.UploadAndProcessAsync(Bilderman.Id, "muuk.pdf", Invoices.Sale(1860m));         // KM 360
        var purchase = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase(1240m));   // KM 240
        await host.UploadAndProcessAsync(Bilderman.Id, "ost2.pdf", Invoices.Purchase(124m, number: "X-1"));   // kinnitamata
        await host.Documents.ConfirmAsync(Bilderman.Id, sale.Id);
        await host.Documents.ConfirmAsync(Bilderman.Id, purchase.Id);

        var period = Period.Month(2026, 11);
        var report = MonthReport.Build(period, await host.Documents.ListAsync(Bilderman.Id, period));

        Assert.Equal(360m, report.OutputVat);
        Assert.Equal(240m, report.InputVat);
        Assert.Equal(120m, report.Payable);
        Assert.Equal(1, report.UnconfirmedCount);
    }

    [Fact]
    public async Task Csv_has_one_row_per_confirmed_document()
    {
        using var host = new TestHost();
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());
        await host.Documents.ConfirmAsync(Bilderman.Id, doc.Id);

        var period = Period.Month(2026, 11);
        var csv = System.Text.Encoding.UTF8.GetString(MonthReport.Build(period, await host.Documents.ListAsync(Bilderman.Id, period)).ToCsv());

        Assert.Equal(2, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains(";ost.pdf", csv);
    }
}

public class MappingTests
{
    [Fact]
    public void Extraction_roundtrips_through_database_shape()
    {
        var original = Invoices.Purchase();
        var back = original.ToData().ToExtraction();

        Assert.Equal(original.InvoiceDate, back.InvoiceDate);
        Assert.Equal(original.TotalAmount, back.TotalAmount);
        Assert.Equal(original.SupplierCountry, back.SupplierCountry);
    }

    [Fact]
    public void Bad_model_values_are_cleaned()
    {
        var x = Invoices.Purchase();
        x.SupplierCountry = "Estonia";
        x.InvoiceDate = "5. nov";
        x.Currency = " eur ";

        var data = x.ToData();

        Assert.Null(data.SupplierCountry);
        Assert.Null(data.InvoiceDate);
        Assert.Equal("EUR", data.Currency);
    }
}

public class DatabaseModelTests
{
    [Fact]
    public void Postgres_model_builds_without_a_database()
    {
        // Npgsql pakkuja + skeemi SQL ilma ühenduseta: püüab kinni vead mudelis (tüübid, võtmed, omatud tüübid).
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=x").Options;
        using var db = new AppDbContext(options);

        var sql = db.Database.GenerateCreateScript();

        Assert.Contains("\"Documents\"", sql);
        Assert.Contains("\"Data_TotalAmount\" numeric(18,2)", sql);
        Assert.Contains("CREATE UNIQUE INDEX", sql);
    }
}
