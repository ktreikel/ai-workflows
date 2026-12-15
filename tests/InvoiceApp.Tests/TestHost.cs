using InvoiceApp.Data;
using InvoiceApp.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceApp.Tests;

/// <summary>Testikeskkond: mälus andmebaas, ajutine failikaust, võlts-Claude. Päris PostgreSQL-i ega API-t pole vaja.</summary>
sealed class TestHost : IDisposable
{
    public readonly string FilesRoot = Path.Combine(Path.GetTempPath(), "invoiceapp-tests", Guid.NewGuid().ToString("N"));
    public readonly TestDbFactory Db = new(Guid.NewGuid().ToString());
    public readonly ExtractionQueue Queue = new();
    public readonly FakeExtractor Extractor = new();
    public readonly IFileStore Files;
    public readonly DocumentService Documents;
    public readonly DocumentProcessor Processor;

    public static readonly Organization Bilderman = new() { Name = "Bilderman grupp OÜ", RegCode = "14827364" };
    public static readonly Organization Other = new() { Name = "Teine Firma OÜ", RegCode = "11111111" };

    public TestHost()
    {
        Files = new LocalFileStore(FilesRoot);
        Documents = new DocumentService(Db, Files, Queue, TimeProvider.System);
        var services = new ServiceCollection().AddSingleton<IInvoiceExtractor>(Extractor).BuildServiceProvider();
        Processor = new DocumentProcessor(Db, Files, services);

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
        try { Directory.Delete(FilesRoot, recursive: true); } catch (IOException) { }
    }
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
