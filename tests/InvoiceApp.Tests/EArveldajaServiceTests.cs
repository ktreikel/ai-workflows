using System.Net;
using System.Text.Json.Nodes;
using InvoiceApp.Data;
using InvoiceApp.Services;
using InvoiceCollector.EArveldaja;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static InvoiceApp.Tests.TestHost;

namespace InvoiceApp.Tests;

/// <summary>Võlts e-arveldaja: vastab nagu RIK-i API ja jätab päringud meelde.</summary>
sealed class FakeEArveldaja : HttpMessageHandler
{
    public List<(string Method, string Path, JsonNode? Body)> Calls { get; } = [];
    public bool RejectRegister { get; set; }
    /// <summary>Selle hosti päringutele vastatakse 401 (võti tehtud teises keskkonnas).</summary>
    public string? UnauthorizedHost { get; set; }
    int _next = 100;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Assert.True(request.Headers.Contains("X-AUTH-KEY"));
        var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct));
        var path = request.RequestUri!.AbsolutePath.Replace("/v1/", "");
        Calls.Add((request.Method.Method, path, body));
        if (request.RequestUri.Host == UnauthorizedHost)
            return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") };

        string json = (request.Method.Method, path) switch
        {
            ("GET", "vat_info") => """{"vat_number":"EE102345678","tax_refnumber":"14827363"}""",
            ("GET", "clients") => """{"current_page":1,"total_pages":1,"items":[{"id":9,"name":"Bolt Operations OÜ","code":"14532901","is_supplier":true}]}""",
            ("GET", "accounts") => """[{"id":1516,"name_est":"Maksu- ja Tolliameti ettemaksukonto","is_valid":true},{"id":2110,"name_est":"Võlad omanikule","is_valid":true},{"id":5000,"name_est":"Mitmesugused tegevuskulud","is_valid":true}]""",
            ("GET", "purchase_articles") => """[{"id":7,"name_est":"Kontoritarbed","accounts_id":5000,"level":2},{"id":8,"name_est":"Pealkiri","accounts_id":null,"level":1}]""",
            ("GET", "bank_accounts") => """[{"id":1,"account_name_est":"LHV","account_no":"EE387700771000000001","iban_code":"EE387700771000000001","accounts_dimensions_id":55}]""",
            ("GET", var p) when p.StartsWith("purchase_invoices/") => """{"id":100,"clients_id":9}""",
            ("POST", _) => $$"""{"code":0,"created_object_id":{{_next++}}}""",
            ("PATCH", var p) when p.EndsWith("/register") && RejectRegister => """{"code":2,"messages":["Periood on suletud"]}""",
            _ => """{"code":0}""",
        };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
    }

    public sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}

public class EArveldajaServiceTests
{
    static readonly EArveldajaKey Key = new("id", "pub", "pass");

    static async Task<(TestHost Host, FakeEArveldaja Fake, EArveldajaService Service, BankService Bank)> SetupAsync(bool vatRegistered = true)
    {
        var host = new TestHost();
        if (vatRegistered)
        {
            await using var db = host.Db.CreateDbContext();
            (await db.Organizations.FirstAsync(o => o.Id == Bilderman.Id)).VatNumber = "EE102345678";
            await db.SaveChangesAsync();
        }
        var fake = new FakeEArveldaja();
        var service = new EArveldajaService(host.Db, new EphemeralDataProtectionProvider(), new FakeEArveldaja.Factory(fake), host.Files, TimeProvider.System);
        await service.ConnectAsync(Bilderman.Id, Key, demo: false);
        return (host, fake, service, new BankService(host.Db, TimeProvider.System));
    }

    [Fact]
    public async Task Connect_checks_the_key_and_stores_it_encrypted()
    {
        var (host, fake, _, _) = await SetupAsync();
        using var _h = host;
        await using var db = host.Db.CreateDbContext();
        var org = await db.Organizations.FirstAsync(o => o.Id == Bilderman.Id);
        Assert.Equal("päris, EE102345678", org.EArveldajaConnectedAs);
        Assert.DoesNotContain("pass", org.EArveldajaKeyProtected);
        Assert.Contains(fake.Calls, c => c.Path == "vat_info");
    }

    [Fact]
    public async Task Key_from_the_other_environment_is_found_with_one_retry()
    {
        using var host = new TestHost();
        var fake = new FakeEArveldaja { UnauthorizedHost = "demo-rmp-api.rik.ee" };
        var service = new EArveldajaService(host.Db, new EphemeralDataProtectionProvider(), new FakeEArveldaja.Factory(fake), host.Files, TimeProvider.System);

        var who = await service.ConnectAsync(Bilderman.Id, Key, demo: true);     // kasutaja jättis demo linnukese peale

        Assert.StartsWith("päris", who);
        Assert.Equal(2, fake.Calls.Count);
        await using var db = host.Db.CreateDbContext();
        Assert.False((await db.Organizations.FirstAsync(o => o.Id == Bilderman.Id)).EArveldajaDemo);

        var both = new EArveldajaService(host.Db, new EphemeralDataProtectionProvider(), new FakeEArveldaja.Factory(new AlwaysUnauthorized()), host.Files, TimeProvider.System);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => both.ConnectAsync(Bilderman.Id, Key, demo: false));
        Assert.Contains("ei demo- ega päris", ex.Message);
    }

    [Fact]
    public async Task Demo_gets_only_a_fictional_sample_never_real_data()
    {
        using var host = new TestHost();
        var fake = new FakeEArveldaja();
        var service = new EArveldajaService(host.Db, new EphemeralDataProtectionProvider(), new FakeEArveldaja.Factory(fake), host.Files, TimeProvider.System);
        await service.ConnectAsync(Bilderman.Id, Key, demo: true);
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());
        await host.Documents.ConfirmAsync(Bilderman.Id, doc.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendPurchasesAsync(Bilderman.Id, Period.Month(2026, 11)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendBankAsync(Bilderman.Id, Period.Month(2026, 11)));

        var message = await service.SendDemoSampleAsync(Bilderman.Id);

        Assert.Contains("Näidisarve DEMO-", message);
        Assert.Contains("Näidis Tarnija OÜ", message);                                  // mitte demofirma suvaline tarnija
        Assert.Equal("19999992", (string?)fake.Calls.Single(c => c is { Method: "POST", Path: "clients" }).Body!["code"]);
        var writes = fake.Calls.Where(c => c.Method != "GET" && c.Body is not null).Select(c => c.Body!.ToJsonString()).ToList();
        Assert.NotEmpty(writes);
        Assert.All(writes, w =>
        {
            Assert.DoesNotContain("Bilderman", w);
            Assert.DoesNotContain("Tarnija N", w);
            Assert.DoesNotContain("14827364", w);
        });
        Assert.Contains(fake.Calls, c => c.Method == "PUT" && c.Path.EndsWith("/document_user"));
        var pdf = Convert.FromBase64String((string)fake.Calls.Single(c => c.Method == "PUT").Body!["contents"]!);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.Contains(fake.Calls, c => c.Method == "PATCH" && c.Path.StartsWith("transactions/"));
        Assert.NotNull(fake.Calls.Single(c => c is { Method: "POST", Path: "transactions" }).Body!["clients_id"]);
    }

    sealed class AlwaysUnauthorized : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") });
    }

    [Fact]
    public async Task Purchase_needs_cost_then_creates_supplier_invoice_file_and_registers_once()
    {
        var (host, fake, service, _) = await SetupAsync();
        using var _h = host;
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());
        await host.Documents.ConfirmAsync(Bilderman.Id, doc.Id);
        var nov = Period.Month(2026, 11);

        var first = await service.SendPurchasesAsync(Bilderman.Id, nov);
        Assert.Equal((0, 1), (first.Sent, first.Failed));                         // kulukonto valimata

        await service.SetSupplierCostAsync(Bilderman.Id, (await host.Documents.GetAsync(Bilderman.Id, doc.Id))!, 7, false);
        var second = await service.SendPurchasesAsync(Bilderman.Id, nov);
        var third = await service.SendPurchasesAsync(Bilderman.Id, nov);

        Assert.Equal((1, 0), (second.Sent, second.Failed));
        Assert.Equal(0, third.Sent);                                            // ei saadeta topelt
        Assert.Equal(1, fake.Calls.Count(c => c is { Method: "POST", Path: "purchase_invoices" }));
        Assert.Equal(1, fake.Calls.Count(c => c is { Method: "POST", Path: "clients" }));   // tarnijat polnud – loodi
        var invoice = fake.Calls.Single(c => c is { Method: "POST", Path: "purchase_invoices" }).Body!;
        var item = invoice["items"]![0]!;
        Assert.Equal(("24", 5000, 1000m), ((string?)item["vat_rate_dropdown"], (int)item["purchase_accounts_id"]!, (decimal)item["total_net_price"]!));
        Assert.Contains(fake.Calls, c => c.Method == "PUT" && c.Path.EndsWith("/document_user") && (string?)c.Body!["name"] == "ost.pdf");
        Assert.Contains(fake.Calls, c => c.Method == "PATCH" && c.Path.EndsWith("/register"));

        var saved = await host.Documents.GetAsync(Bilderman.Id, doc.Id);
        Assert.NotNull(saved!.EArveldajaId);
        Assert.Null(saved.EArveldajaError);
    }

    [Fact]
    public async Task Failed_register_keeps_the_id_so_nothing_is_created_twice()
    {
        var (host, fake, service, _) = await SetupAsync();
        using var _h = host;
        fake.RejectRegister = true;
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());
        await host.Documents.ConfirmAsync(Bilderman.Id, doc.Id);
        await service.SetSupplierCostAsync(Bilderman.Id, (await host.Documents.GetAsync(Bilderman.Id, doc.Id))!, 7, false);

        var result = await service.SendPurchasesAsync(Bilderman.Id, Period.Month(2026, 11));
        await service.SendPurchasesAsync(Bilderman.Id, Period.Month(2026, 11));

        Assert.Equal(1, result.Failed);
        Assert.Contains("Periood on suletud", result.Messages.Single());
        Assert.Equal(1, fake.Calls.Count(c => c is { Method: "POST", Path: "purchase_invoices" }));
    }

    [Fact]
    public async Task Bank_rows_link_to_sent_invoice_or_chosen_account()
    {
        var (host, fake, service, bank) = await SetupAsync();
        using var _h = host;
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());
        await host.Documents.ConfirmAsync(Bilderman.Id, doc.Id);
        await bank.ImportAsync(Bilderman.Id, Camt.Statement(("2026-11-10", -1240m, "TARNIJA NAIDE AS", "arve 2026-118"), ("2026-11-20", -300m, "Maksu- ja Tolliamet", null)));
        var nov = Period.Month(2026, 11);
        await bank.ConfirmSuggestionsAsync(Bilderman.Id, nov);

        var early = await service.SendBankAsync(Bilderman.Id, nov);
        Assert.Equal(0, early.Sent);                                            // arve saatmata, maksukonto valimata

        await service.SetSupplierCostAsync(Bilderman.Id, (await host.Documents.GetAsync(Bilderman.Id, doc.Id))!, 7, false);
        await service.SendPurchasesAsync(Bilderman.Id, nov);
        var catalog = await service.CatalogAsync(Bilderman.Id);
        Assert.Equal(1516, EArveldajaService.SuggestAccount(BankKind.TaxPayment, catalog!.Accounts));
        await service.SetKindAccountAsync(Bilderman.Id, BankKind.TaxPayment, 1516);

        var result = await service.SendBankAsync(Bilderman.Id, nov);

        Assert.Equal((2, 0), (result.Sent, result.Failed));
        var created = fake.Calls.Where(c => c is { Method: "POST", Path: "transactions" }).Select(c => c.Body!).ToList();
        Assert.All(created, t => Assert.Equal(("C", 55), ((string?)t["type"], (int)t["accounts_dimensions_id"]!)));
        Assert.Contains(created, t => (int?)t["clients_id"] == 9);                     // arvega seotud makse: arve tarnija
        Assert.Contains(created, t => t["clients_id"] is null);                         // maksumakse kontole: tarnijat pole
        var registers = fake.Calls.Where(c => c.Method == "PATCH" && c.Path.StartsWith("transactions/")).Select(c => c.Body!.AsArray()[0]!).ToList();
        Assert.Contains(registers, r => (string?)r["related_table"] == "purchase_invoices");
        Assert.Contains(registers, r => (string?)r["related_table"] == "accounts" && (int)r["related_id"]! == 1516);
        Assert.Single(catalog.Articles);                                        // pealkirjad (kontota) välja
    }
}

public class LinesAndTaxPointTests
{
    static readonly EArveldajaKey Key = new("id", "pub", "pass");

    [Fact]
    public async Task Supply_date_decides_kmd_month_and_lines_must_add_up()
    {
        using var host = new TestHost();
        var x = Invoices.Purchase(date: "2026-12-02");
        x.SupplyDate = "2026-11-30";      // novembri teenus, arve detsembris
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "telia.pdf", x);
        Assert.Equal(new DateOnly(2026, 11, 30), doc.AccountingDate);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Documents.SaveAsync(Bilderman.Id, doc.Id, doc.Data, InvoiceDirection.Purchase, lines: [new DocumentLine { Net = 500m, Vat = 120m }]));

        await host.Documents.SaveAsync(Bilderman.Id, doc.Id, doc.Data, InvoiceDirection.Purchase,
            lines: [new DocumentLine { Description = "Side", Net = 1000m, VatRate = 24m, Vat = 240m }]);
        var saved = (await host.Documents.GetAsync(Bilderman.Id, doc.Id))!;
        Assert.Equal("Side", saved.Lines.Single().Description);
        Assert.Equal(new DateOnly(2026, 11, 30), saved.AccountingDate);
    }

    [Fact]
    public async Task Split_invoice_is_sent_with_own_cost_accounts_without_supplier_default()
    {
        using var host = new TestHost();
        var fake = new FakeEArveldaja();
        var service = new EArveldajaService(host.Db, new EphemeralDataProtectionProvider(), new FakeEArveldaja.Factory(fake), host.Files, TimeProvider.System);
        await service.ConnectAsync(Bilderman.Id, Key, demo: false);
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());   // 1000 + 240
        await host.Documents.SaveAsync(Bilderman.Id, doc.Id, doc.Data, InvoiceDirection.Purchase, purchaseArticleId: 7, lines:
        [
            new DocumentLine { Description = "Kontoritarbed", Net = 800m, VatRate = 24m, Vat = 192m, PurchaseArticleId = 7 },
            new DocumentLine { Description = "Muu", Net = 200m, VatRate = 24m, Vat = 48m },
        ]);
        await host.Documents.ConfirmAsync(Bilderman.Id, doc.Id);

        var result = await service.SendPurchasesAsync(Bilderman.Id, Period.Month(2026, 11));

        Assert.Equal((1, 0), (result.Sent, result.Failed));
        var items = fake.Calls.Single(c => c is { Method: "POST", Path: "purchase_invoices" }).Body!["items"]!.AsArray();
        Assert.Equal([800m, 200m], items.Select(i => (decimal)i!["total_net_price"]!));
        Assert.All(items, i => Assert.Equal(5000, (int)i!["purchase_accounts_id"]!));
    }
}
