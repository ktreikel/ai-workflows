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
    public async Task Same_invoice_in_a_different_file_is_marked_duplicate()
    {
        // Zone saadab sama arve kaks korda: „tellimus vastu võetud“ ja „arve“ kirjas – failid erinevad (räsi erineb).
        using var host = new TestHost();
        var first = await host.UploadAndProcessAsync(Bilderman.Id, "1010375108.pdf", Invoices.Purchase(number: "1010375108"));
        var second = await host.UploadAndProcessAsync(Bilderman.Id, "1010375108 (1).pdf", Invoices.Purchase(number: "1010 375108"));

        Assert.Equal(DocumentStatus.NeedsReview, first.Status);
        Assert.Equal(DocumentStatus.Rejected, second.Status);
        Assert.Contains("duplikaat", second.StatusReason);
    }

    [Fact]
    public async Task Same_number_from_another_supplier_is_not_duplicate()
    {
        using var host = new TestHost();
        await host.UploadAndProcessAsync(Bilderman.Id, "a.pdf", Invoices.Purchase(number: "100"));
        var other = Invoices.Purchase(number: "100");
        other.SupplierName = "Teine Tarnija OÜ";
        other.SupplierRegCode = "10000099";

        Assert.Equal(DocumentStatus.NeedsReview, (await host.UploadAndProcessAsync(Bilderman.Id, "b.pdf", other)).Status);
    }

    [Fact]
    public async Task Invoice_can_be_moved_to_the_month_it_was_received()
    {
        // Oktoobri arve tuli pärast oktoobri KMD esitamist → sisendkäibemaks novembris (KMS § 31 lg 9).
        using var host = new TestHost();
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "telia.pdf", Invoices.Purchase(date: "2026-10-31"));
        Assert.Equal(new DateOnly(2026, 10, 31), doc.AccountingDate);

        await host.Documents.SaveAsync(Bilderman.Id, doc.Id, doc.Data, InvoiceDirection.Purchase, accountingMonth: new DateOnly(2026, 11, 1));

        Assert.Single(await host.Documents.ListAsync(Bilderman.Id, Period.Month(2026, 11)));
        Assert.Empty(await host.Documents.ListAsync(Bilderman.Id, Period.Month(2026, 10)));

        // Tagasi arve kuupäeva kuusse
        await host.Documents.SaveAsync(Bilderman.Id, doc.Id, doc.Data, InvoiceDirection.Purchase, accountingMonth: new DateOnly(2026, 10, 1));
        Assert.Equal(new DateOnly(2026, 10, 31), (await host.Documents.GetAsync(Bilderman.Id, doc.Id))!.AccountingDate);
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
    public async Task Duplicates_confirmed_earlier_are_not_counted_twice()
    {
        using var host = new TestHost();
        var a = await host.UploadAndProcessAsync(Bilderman.Id, "a.pdf", Invoices.Purchase(1240m, number: "77"));
        await host.Documents.ConfirmAsync(Bilderman.Id, a.Id);
        // Vana olukord: teine koopia jõudis kinnitatuks enne duplikaadikontrolli
        var b = await host.UploadAndProcessAsync(Bilderman.Id, "b.pdf", Invoices.Purchase(1240m, number: "78"));
        var copy = b.Data.Clone();
        copy.InvoiceNumber = "77";
        await host.Documents.SaveAsync(Bilderman.Id, b.Id, copy, InvoiceDirection.Purchase);
        await host.Documents.ConfirmAsync(Bilderman.Id, b.Id);

        var period = Period.Month(2026, 11);
        var report = MonthReport.Build(period, await host.Documents.ListAsync(Bilderman.Id, period));

        Assert.Equal(240m, report.InputVat);                 // mitte 480
        Assert.Equal("b.pdf", Assert.Single(report.Duplicates).FileName);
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

public class SqliteTests
{
    // Need testid jooksevad PÄRIS SQLite'iga (mälus). EF InMemory ei tõlgi päringuid SQL-iks –
    // nt DateTimeOffset'i järgi sorteerimine kukub SQLite'is, aga InMemory's mitte.

    [Fact]
    public async Task Queries_translate_to_sqlite()
    {
        using var host = new TestHost(sqlite: true);
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());

        Assert.Single(await host.Documents.ListOpenAsync(Bilderman.Id));      // ORDER BY UploadedAt (DateTimeOffset)
        Assert.Single(await host.Documents.ListAsync(Bilderman.Id, Period.Month(2026, 11)));  // DateOnly vahemik
        Assert.Single(await host.Documents.MonthsAsync(Bilderman.Id));
        Assert.Equal(1240m, (await host.Documents.GetAsync(Bilderman.Id, doc.Id))!.Data.TotalAmount);
    }

    [Fact]
    public async Task Database_refuses_the_same_file_twice_in_one_organization()
    {
        using var host = new TestHost(sqlite: true);
        await host.Documents.UploadAsync(Bilderman.Id, "a.pdf", Pdf("sama"), DocumentSource.Upload);

        await using var db = host.Db.CreateDbContext();
        db.Documents.Add(new Document { OrganizationId = Bilderman.Id, FileName = "b.pdf", Sha256 = (await db.Documents.FirstAsync()).Sha256, StoragePath = "x" });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Migrations_create_the_same_schema_as_the_model()
    {
        // Rakendus loob andmebaasi migratsioonidest (mitte EnsureCreated). Kui keegi muudab Entities.cs
        // ja unustab migratsiooni teha, kukub see test – mitte kasutaja programm.
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);

        await db.Database.MigrateAsync();

        Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges(), "Mudel muutus, aga migratsioon puudub – käivita GitHubis „EF migratsioon“.");
        Assert.Equal(0, await db.Documents.CountAsync());
    }

    [Fact]
    public void Schema_has_unique_file_index()
    {
        using var factory = new SqliteDbFactory();
        using var db = factory.CreateDbContext();

        var sql = db.Database.GenerateCreateScript();

        Assert.Contains("CREATE UNIQUE INDEX \"IX_Documents_OrganizationId_Sha256\"", sql);
    }
}

public class OrganizationSettingsTests
{
    [Fact]
    public async Task Api_key_is_stored_encrypted_and_only_hint_is_visible()
    {
        using var host = new TestHost();
        var settings = new OrganizationSettings(host.Db, new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());

        await settings.SetApiKeyAsync(Bilderman.Id, "sk-ant-test-1234567890AbCd");
        var org = (await settings.GetAsync(Bilderman.Id))!;

        Assert.DoesNotContain("1234567890", org.AnthropicApiKeyProtected);   // andmebaasis pole lahtist võtit
        Assert.Equal("…AbCd", org.AnthropicApiKeyHint);
        Assert.Equal("sk-ant-test-1234567890AbCd", settings.GetApiKey(org));
    }

    [Fact]
    public async Task Company_change_affects_who_we_are()
    {
        using var host = new TestHost();
        var settings = new OrganizationSettings(host.Db, new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());

        await settings.UpdateCompanyAsync(Bilderman.Id, "Uus Nimi OÜ", "10000001", "ee100000001");
        var org = (await settings.GetAsync(Bilderman.Id))!;

        Assert.Equal("Uus Nimi OÜ", org.Name);
        Assert.Equal("EE100000001", org.VatNumber);
    }
}

public class CurrencyTests
{
    static InvoiceExtraction UsdService(decimal net = 108m) => new()
    {
        DocumentType = DocumentType.Invoice,
        SupplierName = "Cloud Example Inc.", SupplierCountry = "US",
        BuyerName = "Bilderman grupp OÜ", BuyerRegCode = "14827364",
        InvoiceNumber = "INV-1", InvoiceDate = "2026-11-08", Currency = "USD",
        NetAmount = net, VatAmount = 0, TotalAmount = net, ReverseChargeMentioned = true,
    };

    [Fact]
    public async Task Usd_invoice_gets_ecb_rate_and_vat_in_eur()
    {
        using var host = new TestHost();
        var doc = await host.UploadAndProcessAsync(TestHost.Bilderman.Id, "cloud.pdf", UsdService(108m));

        Assert.Equal(1.08m, doc.EurRate);
        var vat = doc.Vat();
        Assert.Equal("EUR", vat.Currency);
        Assert.Equal(24.00m, vat.ReverseChargeVat);          // 108 USD / 1,08 = 100 EUR × 24%
        Assert.False(vat.NeedsAttention);
        Assert.Contains("Algselt 108,00 USD", vat.Explanation);
    }

    [Fact]
    public async Task Without_rate_invoice_is_left_out_of_the_estimate_and_can_be_refreshed()
    {
        using var host = new TestHost();
        host.Rates.Offline = true;
        var doc = await host.UploadAndProcessAsync(TestHost.Bilderman.Id, "cloud.pdf", UsdService());
        await host.Documents.ConfirmAsync(TestHost.Bilderman.Id, doc.Id);
        var period = Period.Month(2026, 11);

        var before = MonthReport.Build(period, await host.Documents.ListAsync(TestHost.Bilderman.Id, period));
        Assert.Equal(1, before.NonEurCount);
        Assert.Equal(0m, before.ReverseChargeVat);

        host.Rates.Offline = false;
        Assert.Equal(1, await host.Documents.RefreshRatesAsync(TestHost.Bilderman.Id, period));

        var after = MonthReport.Build(period, await host.Documents.ListAsync(TestHost.Bilderman.Id, period));
        Assert.Equal(0, after.NonEurCount);
        Assert.Equal(24.00m, after.ReverseChargeVat);
        Assert.Equal(24.00m, after.InputVat);                // pöördmaksustamine: sama summa maha
    }
}
