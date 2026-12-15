using InvoiceApp.Data;
using InvoiceApp.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Tests;

/// <summary>Testikeskkond: mälus andmebaas, ajutine failikaust, võlts-Claude. Päris PostgreSQL-i ega API-t pole vaja.</summary>
sealed class TestHost : IDisposable
{
    public readonly string FilesRoot = Path.Combine(Path.GetTempPath(), "invoiceapp-tests", Guid.NewGuid().ToString("N"));
    public readonly IDbContextFactory<AppDbContext> Db;
    public readonly ExtractionQueue Queue = new();
    public readonly FakeExtractor Extractor = new();
    public readonly FakeRates Rates = new();
    public readonly IFileStore Files;
    public readonly DocumentService Documents;
    public readonly DocumentProcessor Processor;

    public static readonly Organization Bilderman = new() { Name = "Bilderman grupp OÜ", RegCode = "14827364" };
    public static readonly Organization Other = new() { Name = "Teine Firma OÜ", RegCode = "11111111" };

    /// <param name="sqlite">true = päris SQLite (mälus) – kontrollib, et päringud tõlgitakse SQL-iks; false = EF InMemory (kiirem).</param>
    public TestHost(bool sqlite = false)
    {
        Db = sqlite ? new SqliteDbFactory() : new TestDbFactory(Guid.NewGuid().ToString());
        Files = new LocalFileStore(FilesRoot);
        Documents = new DocumentService(Db, Files, Queue, TimeProvider.System, Rates);
        Processor = new DocumentProcessor(Db, Files, new FakeExtractorFactory(Extractor), Rates);

        using var db = Db.CreateDbContext();
        db.Organizations.AddRange(
            new Organization { Id = Bilderman.Id, Name = Bilderman.Name, RegCode = Bilderman.RegCode },
            new Organization { Id = Other.Id, Name = Other.Name, RegCode = Other.RegCode });
        db.SaveChanges();
    }

    /// <summary>Väike, aga päris PDF-i päisega fail – sisu järgi erinev, et räsi oleks erinev.</summary>
    public static byte[] Pdf(string content) => System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n" + content);

    /// <summary>Lae üles ja töötle kohe (nagu taustatöötaja teeks).</summary>
    public async Task<Document> UploadAndProcessAsync(Guid orgId, string fileName, InvoiceExtraction extracted)
    {
        Extractor.Next[fileName] = extracted;
        var upload = await Documents.UploadAsync(orgId, fileName, Pdf(fileName), DocumentSource.Upload,
            receivedAt: new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.FromHours(2)));
        await Processor.ProcessAsync(upload.Document.Id);
        return (await Documents.GetAsync(orgId, upload.Document.Id))!;
    }

    public void Dispose()
    {
        (Db as IDisposable)?.Dispose();
        try { Directory.Delete(FilesRoot, recursive: true); } catch (IOException) { }
    }
}

/// <summary>Päris SQLite mälus: ühendus peab olema avatud kogu testi vältel, muidu andmebaas kaob.</summary>
sealed class SqliteDbFactory : IDbContextFactory<AppDbContext>, IDisposable
{
    readonly SqliteConnection _connection = new("Data Source=:memory:");
    readonly DbContextOptions<AppDbContext> _options;

    public SqliteDbFactory()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();
    }

    public AppDbContext CreateDbContext() => new(_options);

    public void Dispose() => _connection.Dispose();
}

/// <summary>Võlts-EKP: USD kurss 1,08 kõigil päevadel; Offline = võrk maas.</summary>
sealed class FakeRates : IExchangeRates
{
    public bool Offline { get; set; }

    public Task<InvoiceCollector.Currency.ExchangeRate?> GetAsync(string currency, DateOnly date, CancellationToken ct = default) =>
        Task.FromResult(Offline || currency != "USD" ? null : new InvoiceCollector.Currency.ExchangeRate("USD", date, 1.08m));
}

sealed class FakeExtractorFactory(IInvoiceExtractor extractor) : IExtractorFactory
{
    public IInvoiceExtractor Create(Organization organization) => new InvoiceCollector.EInvoice.EInvoiceFirstExtractor(() => extractor);
}

sealed class TestDbFactory(string name) : IDbContextFactory<AppDbContext>
{
    readonly DbContextOptions<AppDbContext> _options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(name).Options;

    public AppDbContext CreateDbContext() => new(_options);
}

sealed class FakeExtractor : IInvoiceExtractor
{
    public Dictionary<string, InvoiceExtraction> Next { get; } = new();

    public Task<ExtractionOutcome> ExtractAsync(MailAttachment document, CancellationToken cancellationToken = default) =>
        Next.TryGetValue(document.FileName, out var data)
            ? Task.FromResult(new ExtractionOutcome(data, new TokenUsage(1500, 200), TimeSpan.FromMilliseconds(10), "fake-model"))
            : throw new InvoiceExtractionException("loetamatu PDF");
}

static class Invoices
{
    public static InvoiceExtraction Purchase(decimal total = 1240m, string date = "2026-11-05", string number = "2026-118") => new()
    {
        DocumentType = DocumentType.Invoice,
        SupplierName = "Tarnija Näide AS", SupplierRegCode = "10000001", SupplierCountry = "EE",
        BuyerName = "Bilderman grupp OÜ", BuyerRegCode = "14827364",
        InvoiceNumber = number, InvoiceDate = date, Currency = "EUR",
        NetAmount = Math.Round(total / 1.24m, 2), VatAmount = total - Math.Round(total / 1.24m, 2), TotalAmount = total,
    };

    public static InvoiceExtraction Sale(decimal total = 1860m) => new()
    {
        DocumentType = DocumentType.Invoice,
        SupplierName = "Bilderman grupp OÜ", SupplierRegCode = "14827364", SupplierCountry = "EE",
        BuyerName = "Klient Näide OÜ", BuyerRegCode = "10000008",
        InvoiceNumber = "B-2026-014", InvoiceDate = "2026-11-20", Currency = "EUR",
        NetAmount = Math.Round(total / 1.24m, 2), VatAmount = total - Math.Round(total / 1.24m, 2), TotalAmount = total,
    };
}
