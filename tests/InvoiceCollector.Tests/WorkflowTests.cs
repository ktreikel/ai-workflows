using InvoiceCollector.Evals;
using InvoiceCollector.Gmail;
using MimeKit;
using static InvoiceCollector.Tests.TestData;

namespace InvoiceCollector.Tests;

public class PeriodTests
{
    [Fact]
    public void Previous_month_of_mid_december() =>
        Assert.Equal(new Period(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)), Period.PreviousMonth(new DateOnly(2026, 12, 15)));

    [Fact]
    public void Previous_month_of_january_is_last_december() =>
        Assert.Equal(Period.Month(2025, 12), Period.PreviousMonth(new DateOnly(2026, 1, 3)));

    [Fact]
    public void Parses_year_month_and_shows_estonian_name()
    {
        var period = Period.Parse("2026-11");

        Assert.Equal("2026-11", period.Key);
        Assert.Equal("november 2026", period.DisplayName);
        Assert.Throws<FormatException>(() => Period.Parse("nov"));
    }
}

public class DeduplicatorTests
{
    static ProcessedDocument Doc(string file, InvoiceExtraction data, string received = "2026-11-20T10:00:00+02:00", byte[]? bytes = null) =>
        new(Mail(file, received, bytes), new ExtractionOutcome(data, TokenUsage.Zero, TimeSpan.Zero, "fake"), FilterDecision.Include("test"));

    [Fact]
    public void Same_supplier_and_number_is_kept_once_earliest_wins()
    {
        var docs = Deduplicator.RemoveDuplicates([
            Doc("hiljem.pdf", Invoice(number: "2026-118"), received: "2026-11-21T10:00:00+02:00"),
            Doc("varem.pdf", Invoice(number: "2026 118"), received: "2026-11-06T10:00:00+02:00"),
        ]);

        Assert.Equal(Decision.Include, docs.Single(d => d.Source.FileName == "varem.pdf").Decision.Decision);
        Assert.Equal(Decision.Skip, docs.Single(d => d.Source.FileName == "hiljem.pdf").Decision.Decision);
    }

    [Fact]
    public void Identical_file_is_duplicate_even_without_invoice_number()
    {
        var bytes = "sama sisu"u8.ToArray();
        var docs = Deduplicator.RemoveDuplicates([
            Doc("a.pdf", Invoice(number: null), bytes: bytes),
            Doc("b.pdf", Invoice(number: null), bytes: bytes),
        ]);

        Assert.Single(docs, d => d.Decision.Decision == Decision.Include);
    }

    [Fact]
    public void Same_number_from_different_suppliers_is_not_duplicate()
    {
        var docs = Deduplicator.RemoveDuplicates([
            Doc("a.pdf", Invoice(number: "1", supplier: "Tarnija A OÜ")),
            Doc("b.pdf", Invoice(number: "1", supplier: "Tarnija B OÜ")),
        ]);

        Assert.All(docs, d => Assert.Equal(Decision.Include, d.Decision.Decision));
    }
}

public class DraftComposerTests
{
    [Fact]
    public void Draft_has_subject_recipient_attachments_and_totals_per_currency()
    {
        var docs = new[]
        {
            new ProcessedDocument(Mail("a.pdf"), new ExtractionOutcome(Invoice(total: 1240m), TokenUsage.Zero, TimeSpan.Zero, "f"), FilterDecision.Include("")),
            new ProcessedDocument(Mail("b.pdf"), new ExtractionOutcome(Invoice(number: "K-12", total: -124m), TokenUsage.Zero, TimeSpan.Zero, "f"), FilterDecision.Include("")),
            new ProcessedDocument(Mail("c.pdf"), new ExtractionOutcome(Invoice(number: "INV-1", supplier: "Cloud Example Inc.", total: 49m, currency: "USD", supplierCountry: "US"), TokenUsage.Zero, TimeSpan.Zero, "f"), FilterDecision.Include("")),
        };

        var message = DraftComposer.Compose(docs, November, Us, "raamatupidaja@naide.ee", "kert@naide.ee");

        Assert.Equal("Bilderman grupp OÜ ostuarved – november 2026", message.Subject);
        Assert.Equal("raamatupidaja@naide.ee", message.To.Mailboxes.Single().Address);
        Assert.Equal(3, message.Attachments.OfType<MimePart>().Count(a => a.FileName.EndsWith(".pdf")));
        Assert.Contains(message.Attachments.OfType<MimePart>(), a => a.FileName == "kaibemaks-2026-11.csv");
        Assert.Contains(message.Attachments.OfType<MimePart>(), a => a.FileName == "2026-11-05 Tarnija Näide AS 2026-118.pdf");

        var totals = DraftComposer.Totals(docs);
        Assert.Equal(1116m, totals.Single(t => t.Currency == "EUR").Total);   // 1240 - 124
        Assert.Equal(49m, totals.Single(t => t.Currency == "USD").Total);     // valuutasid ei liideta
    }
}

public class CollectorServiceTests
{
    [Fact]
    public async Task Collects_only_our_invoices_from_the_period_and_flags_unreadable_ones()
    {
        var mail = new FakeMailSource(
            Mail("meie.pdf"),
            Mail("eraisik.pdf"),
            Mail("pakkumine.pdf"),
            Mail("katki.pdf"));
        var extractor = new FakeExtractor(new()
        {
            ["meie.pdf"] = Invoice(),
            ["eraisik.pdf"] = Invoice(buyerName: "Mari Maasikas", buyerRegCode: null, number: "E-1"),
            ["pakkumine.pdf"] = Invoice(type: DocumentType.Quote, number: "P-1"),
        });
        var service = new InvoiceCollectorService(mail, extractor, new CollectorOptions { Company = Us, AccountantEmail = "rp@naide.ee" });

        var result = await service.CollectAsync(November, today: new DateOnly(2026, 12, 15));

        Assert.Equal(new[] { "meie.pdf" }, result.Included.Select(d => d.Source.FileName));
        Assert.Equal(new[] { "katki.pdf" }, result.NeedsReview.Select(d => d.Source.FileName));
        Assert.Equal(2, result.Skipped.Count());
        Assert.NotNull(result.Draft);
        Assert.Equal(2, result.Draft!.Attachments.Count()); // PDF + käibemaksu CSV

        // Otsiti novembri algusest kuni 10 päeva pärast lõppu
        Assert.Equal((new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 10)), mail.LastQuery);
    }

    [Fact]
    public async Task Sales_invoices_go_to_their_own_section()
    {
        var sale = Invoice(supplier: "Bilderman grupp OÜ", buyerName: "Klient Näide OÜ", buyerRegCode: "10000008", number: "B-1", total: 1860m);
        sale.SupplierRegCode = "14827364";
        var service = new InvoiceCollectorService(
            new FakeMailSource(Mail("ost.pdf"), Mail("muuk.pdf")),
            new FakeExtractor(new() { ["ost.pdf"] = Invoice(), ["muuk.pdf"] = sale }),
            new CollectorOptions { Company = Us, AccountantEmail = "rp@naide.ee" });

        var result = await service.CollectAsync(November, today: new DateOnly(2026, 12, 15));

        Assert.Equal(InvoiceDirection.Sale, result.Included.Single(d => d.Source.FileName == "muuk.pdf").Direction);
        Assert.Equal("Bilderman grupp OÜ ostu- ja müügiarved – november 2026", result.Draft!.Subject);
        Assert.Contains(result.Draft.Attachments.OfType<MimePart>(), a => a.FileName == "2026-11-05 müük Klient Näide OÜ B-1.pdf");
        Assert.Contains("Müügiarved (1 tk)", result.Draft.TextBody);
    }

    [Fact]
    public async Task No_draft_when_nothing_is_included()
    {
        var service = new InvoiceCollectorService(
            new FakeMailSource(Mail("eraisik.pdf")),
            new FakeExtractor(new() { ["eraisik.pdf"] = Invoice(buyerName: "Mari Maasikas", buyerRegCode: null) }),
            new CollectorOptions { Company = Us, AccountantEmail = "rp@naide.ee" });

        var result = await service.CollectAsync(November, today: new DateOnly(2026, 12, 3));

        Assert.Null(result.Draft);
    }
}

public class GmailHelperTests
{
    [Fact]
    public void Query_searches_pdf_attachments_with_a_day_of_margin() =>
        Assert.Equal(
            "has:attachment {filename:pdf filename:xml} after:2026/10/31 before:2026/12/12 -in:drafts",
            GmailClient.BuildQuery(new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 10)));

    [Fact]
    public void Base64Url_roundtrip()
    {
        var data = Enumerable.Range(0, 300).Select(i => (byte)i).ToArray();

        var encoded = Base64Url.Encode(data);

        Assert.DoesNotContain('+', encoded);
        Assert.DoesNotContain('/', encoded);
        Assert.Equal(data, Base64Url.Decode(encoded));
    }
}

public class InvoiceEvalDataTests
{
    [Fact]
    public void Expected_json_loads_and_every_pdf_exists()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "evals", "invoices");
        var cases = InvoiceEval.Load(Path.Combine(dir, "expected.json"));

        Assert.True(cases.Count >= 10);
        Assert.All(cases, c => Assert.True(File.Exists(Path.Combine(dir, c.File)), c.File));
        foreach (var decision in Enum.GetValues<Decision>())
            Assert.Contains(cases, c => c.Decision == decision);
    }

    [Fact]
    public void Scoring_compares_normalized_values()
    {
        var c = new InvoiceEvalCase
        {
            File = "x.pdf", Note = "", DocumentType = DocumentType.Invoice, Decision = Decision.Include,
            InvoiceNumber = "2026-118", TotalAmount = 1240m, BuyerRegCode = "14827364",
        };
        var outcome = new ExtractionOutcome(Invoice(number: "2026 118", total: 1240.00m, buyerRegCode: "Reg. kood 14827364"), TokenUsage.Zero, TimeSpan.Zero, "f");

        var result = InvoiceEval.Score(c, outcome, FilterDecision.Include(""), null);

        Assert.True(result.AllOk, string.Join(", ", result.Checks.Where(x => !x.Ok).Select(x => $"{x.Field}: {x.Actual} vs {x.Expected}")));
    }
}
