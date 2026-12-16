using System.Net;
using System.Text.Json.Nodes;
using InvoiceCollector.EArveldaja;

namespace InvoiceCollector.Tests;

public class EArveldajaClientTests
{
    static readonly EArveldajaKey Key = new("0123456789abcdef0123456789abcdef", "PUBLIC", "secret");

    sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    sealed class Recorder(Func<HttpRequestMessage, string?, (HttpStatusCode, string)> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string? Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request, body));
            var (status, json) = respond(request, body);
            return new HttpResponseMessage(status) { Content = new StringContent(json) };
        }
    }

    [Fact]
    public void Signature_matches_rik_formula()
    {
        // BASE64(HMAC-SHA-384("apikeyid:time:url", ApiKeyPassword)) – arvutatud Pythoni hmac-iga.
        Assert.Equal("PUBLIC:nhm56sG/UzJHgx8VaGS8Qs17Bx4m24v4o+M/X0Ynb+yo4d4QDwsqP7cnzfWGCx3m",
            EArveldajaClient.Sign(Key, "2026-12-16T10:00:00", "/v1/clients"));
    }

    [Fact]
    public async Task Requests_are_signed_without_query_and_pages_are_followed()
    {
        var handler = new Recorder((req, _) => req.RequestUri!.Query.Contains("page=1")
            ? (HttpStatusCode.OK, """{"current_page":1,"total_pages":2,"items":[{"id":1,"name":"Telia Eesti AS","code":"10234957"}]}""")
            : (HttpStatusCode.OK, """{"current_page":2,"total_pages":2,"items":[{"id":2,"name":"Bolt Operations OÜ"}]}"""));
        var client = new EArveldajaClient(new HttpClient(handler), Key, demo: true, new FixedClock(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero)));

        var clients = await client.GetClientsAsync();

        Assert.Equal(new[] { 1, 2 }, clients.Select(c => c.Id));
        var first = handler.Calls[0].Request;
        Assert.Equal("https://demo-rmp-api.rik.ee/v1/clients?page=1", first.RequestUri!.ToString());
        Assert.Equal("2026-12-16T10:00:00", first.Headers.GetValues("X-AUTH-QUERYTIME").Single());
        Assert.Equal(EArveldajaClient.Sign(Key, "2026-12-16T10:00:00", "/v1/clients"), first.Headers.GetValues("X-AUTH-KEY").Single());
    }

    [Fact]
    public async Task Refusals_and_bad_keys_become_clear_errors()
    {
        var refusing = new EArveldajaClient(new HttpClient(new Recorder((_, _) => (HttpStatusCode.OK, """{"code":3,"messages":["Arve number on juba kasutusel"]}"""))), Key, true);
        var ex = await Assert.ThrowsAsync<EArveldajaException>(() => refusing.CreatePurchaseInvoiceAsync(new JsonObject()));
        Assert.Contains("Arve number on juba kasutusel", ex.Message);

        var unauthorized = new EArveldajaClient(new HttpClient(new Recorder((_, _) => (HttpStatusCode.Unauthorized, "{}"))), Key, false);
        Assert.Contains("401", (await Assert.ThrowsAsync<EArveldajaException>(() => unauthorized.GetVatInfoAsync())).Message);
    }

    [Fact]
    public async Task Transaction_register_sends_distributions()
    {
        var handler = new Recorder((_, _) => (HttpStatusCode.OK, """{"code":0}"""));
        var client = new EArveldajaClient(new HttpClient(handler), Key, false);

        await client.RegisterTransactionAsync(77, [EDistribution.PurchaseInvoice(5, 12.40m), EDistribution.Account(1516, 300m)]);

        var (request, body) = handler.Calls.Single();
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal("https://rmp-api.rik.ee/v1/transactions/77/register", request.RequestUri!.ToString());
        var rows = JsonNode.Parse(body!)!.AsArray();
        Assert.Equal("purchase_invoices", (string?)rows[0]!["related_table"]);
        Assert.Equal(1516, (int)rows[1]!["related_id"]!);
        Assert.Null(rows[0]!["related_sub_id"]);
    }
}

public class PurchaseInvoiceMapperTests
{
    static PurchaseBooking Booking(VatTreatment treatment, decimal net = 100m, decimal vat = 24m, decimal total = 124m, bool vatRegistered = true, string currency = "EUR", decimal? rate = null, bool goods = false) =>
        new(42, "Tarnija Näide AS", "2026-118", new DateOnly(2026, 11, 5), new DateOnly(2026, 11, 5), currency, rate,
            net, vat, total, treatment, new CostAccount(7, 5000, goods), vatRegistered, "Kontoritarbed");

    static JsonObject Item(JsonObject invoice) => invoice["items"]!.AsArray()[0]!.AsObject();

    [Fact]
    public void Invoice_split_into_two_vat_rates_and_two_cost_accounts()
    {
        var lines = new[]
        {
            new BookingLine("Majutus", 100m, 9m, 9m, new CostAccount(8, 5010)),
            new BookingLine("Hommikusöök", 100m, 24m, 24m, new CostAccount(7, 5000)),
        };
        var (invoice, refusal) = PurchaseInvoiceMapper.Map(Booking(VatTreatment.DomesticInputVat, net: 200m, vat: 33m, total: 233m) with { Lines = lines });

        Assert.Null(refusal);
        var items = invoice!["items"]!.AsArray().Select(i => i!.AsObject()).ToList();
        Assert.Equal(["9", "24"], items.Select(i => (string?)i["vat_rate_dropdown"]));
        Assert.Equal([5010, 5000], items.Select(i => (int)i["purchase_accounts_id"]!));
        Assert.Equal(["Majutus", "Hommikusöök"], items.Select(i => (string?)i["custom_title"]));
        Assert.Equal((33m, 233m), ((decimal)invoice["vat_price"]!, (decimal)invoice["gross_price"]!));
    }

    [Fact]
    public void Lines_that_do_not_add_up_are_refused()
    {
        var lines = new[] { new BookingLine("Osa", 90m, 24m, 21.60m, new CostAccount(7, 5000)) };
        var (invoice, refusal) = PurchaseInvoiceMapper.Map(Booking(VatTreatment.DomesticInputVat) with { Lines = lines });
        Assert.Null(invoice);
        Assert.Contains("ei klapi", refusal);
    }

    [Fact]
    public void Line_without_vat_on_domestic_invoice_has_no_rate()
    {
        var lines = new[]
        {
            new BookingLine("Teenus", 100m, null, 24m, new CostAccount(7, 5000)),
            new BookingLine("Riigilõiv", 20m, null, 0m, new CostAccount(9, 5020)),
        };
        var (invoice, refusal) = PurchaseInvoiceMapper.Map(Booking(VatTreatment.DomesticInputVat, net: 120m, vat: 24m, total: 144m) with { Lines = lines });
        Assert.Null(refusal);
        Assert.Equal(["24", "-"], invoice!["items"]!.AsArray().Select(i => (string?)i!["vat_rate_dropdown"]));
    }

    [Fact]
    public void Several_rates_without_lines_point_to_splitting()
    {
        var (_, refusal) = PurchaseInvoiceMapper.Map(Booking(VatTreatment.DomesticInputVat, net: 200m, vat: 33m, total: 233m));
        Assert.Contains("jaga", refusal);
    }

    [Fact]
    public void Domestic_invoice_gets_rate_input_vat_account_and_article()
    {
        var (invoice, refusal) = PurchaseInvoiceMapper.Map(Booking(VatTreatment.DomesticInputVat));
        Assert.Null(refusal);
        var item = Item(invoice!);
        Assert.Equal(("24", 1510, 1, 100m, 7, 5000), ((string?)item["vat_rate_dropdown"], (int)item["vat_accounts_id"]!, (int)item["cl_vat_articles_id"]!, (decimal)item["total_net_price"]!, (int)item["cl_purchase_articles_id"]!, (int)item["purchase_accounts_id"]!));
        Assert.Equal(42, (int)invoice!["clients_id"]!);
        Assert.Equal((24m, 124m), ((decimal)invoice["vat_price"]!, (decimal)invoice["gross_price"]!));   // e-arveldaja võrdleb ridadega
        Assert.Null(item["vat_amount"]);
        Assert.Equal("2026-11-05", (string?)invoice["journal_date"]);
        Assert.Null(invoice["currency_rate"]);
    }

    [Fact]
    public void Rounding_difference_is_given_on_the_row()
    {
        // 55,05 × 9% = 4,9545 → 4,95; arvel 4,96 (tarnija ümardas teisiti) – lubatud vahe, rea KM antakse ette.
        var (invoice, _) = PurchaseInvoiceMapper.Map(Booking(VatTreatment.DomesticInputVat, 55.05m, 4.96m, 60.01m));
        var item = Item(invoice!);
        Assert.Equal((4.96m, 60.01m), ((decimal)item["vat_amount"]!, (decimal)item["project_no_vat_gross_price"]!));
        Assert.Equal(60.01m, (decimal)invoice!["gross_price"]!);
    }

    [Fact]
    public void Old_rate_and_reduced_rates_are_recognized_and_mixed_rates_refused()
    {
        Assert.Equal(22m, PurchaseInvoiceMapper.RateOf(100m, 22m));
        Assert.Equal(9m, PurchaseInvoiceMapper.RateOf(55.05m, 4.95m));
        Assert.Null(PurchaseInvoiceMapper.RateOf(200m, 33m));    // 24% + 9% segamini
        Assert.NotNull(PurchaseInvoiceMapper.Map(Booking(VatTreatment.DomesticInputVat, 200m, 33m, 233m)).Refusal);
    }

    [Fact]
    public void Reverse_charge_is_zero_rate_with_service_or_goods_option()
    {
        var service = Item(PurchaseInvoiceMapper.Map(Booking(VatTreatment.NonEuReverseCharge, 20m, 0m, 20m, currency: "USD", rate: 1.08m)).Invoice!);
        Assert.Equal(("0", 1, 20m), ((string?)service["vat_rate_dropdown"], (int)service["reversed_vat_id"]!, (decimal)service["total_net_price"]!));
        Assert.Null(service["vat_accounts_id"]);
        Assert.Null(service["cl_vat_articles_id"]);

        var goods = Item(PurchaseInvoiceMapper.Map(Booking(VatTreatment.EuReverseCharge, 50m, 0m, 50m, goods: true)).Invoice!);
        Assert.Equal(7, (int)goods["reversed_vat_id"]!);

        var usd = PurchaseInvoiceMapper.Map(Booking(VatTreatment.NonEuReverseCharge, 20m, 0m, 20m, currency: "USD", rate: 1.08m)).Invoice!;
        Assert.Equal(1.08m, (decimal)usd["currency_rate"]!);
        Assert.Equal((0m, 20m), ((decimal)usd["vat_price"]!, (decimal)usd["gross_price"]!));          // pöördmaks: päises KM 0
        Assert.Equal((18.52m, 0m, 18.52m), ((decimal)usd["base_net_price"]!, (decimal)usd["base_vat_price"]!, (decimal)usd["base_gross_price"]!));
    }

    [Fact]
    public void Foreign_vat_and_non_vat_company_put_whole_sum_to_cost()
    {
        var foreign = Item(PurchaseInvoiceMapper.Map(Booking(VatTreatment.ForeignVatCharged, 100m, 21m, 121m)).Invoice!);
        Assert.Equal(("-", 121m), ((string?)foreign["vat_rate_dropdown"], (decimal)foreign["total_net_price"]!));

        var small = Item(PurchaseInvoiceMapper.Map(Booking(VatTreatment.DomesticInputVat, vatRegistered: false)).Invoice!);
        Assert.Equal(("-", 11, 124m), ((string?)small["vat_rate_dropdown"], (int)small["cl_vat_articles_id"]!, (decimal)small["total_net_price"]!));
        var smallInvoice = PurchaseInvoiceMapper.Map(Booking(VatTreatment.DomesticInputVat, vatRegistered: false)).Invoice!;
        Assert.Equal((0m, 124m), ((decimal)smallInvoice["vat_price"]!, (decimal)smallInvoice["gross_price"]!));
        Assert.Null(small["vat_accounts_id"]);
    }

    [Fact]
    public void Unclear_cases_are_refused_not_guessed()
    {
        Assert.NotNull(PurchaseInvoiceMapper.Map(Booking(VatTreatment.Unknown)).Refusal);
        Assert.NotNull(PurchaseInvoiceMapper.Map(Booking(VatTreatment.NonEuReverseCharge, currency: "USD", rate: null)).Refusal);
        Assert.NotNull(PurchaseInvoiceMapper.Map(Booking(VatTreatment.DomesticInputVat, -100m, -24m, -124m)).Refusal);
        Assert.Equal(("EST", "FIN", "USA"), (PurchaseInvoiceMapper.Country3("EE"), PurchaseInvoiceMapper.Country3("fi"), PurchaseInvoiceMapper.Country3("US")));
        Assert.Null(PurchaseInvoiceMapper.Country3("ZZ"));
    }

    [Fact]
    public void Demo_supplier_code_has_valid_check_digit()
    {
        Assert.True(DemoSample.IsValidRegCode(DemoSample.RegCode));
        Assert.True(DemoSample.IsValidRegCode("14827364"));            // päris kood, kontrollnumber klapib
        Assert.False(DemoSample.IsValidRegCode("14827365"));
    }
}
