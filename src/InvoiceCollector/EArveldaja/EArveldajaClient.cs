using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace InvoiceCollector.EArveldaja;

/// <summary>e-arveldaja API võti: ettevõte loob selle e-arveldajas (Seadistused → Üldised seadistused → API).</summary>
public sealed record EArveldajaKey(string KeyId, string PublicKey, string Password)
{
    public bool IsComplete => !string.IsNullOrWhiteSpace(KeyId) && !string.IsNullOrWhiteSpace(PublicKey) && !string.IsNullOrWhiteSpace(Password);
}

public sealed class EArveldajaException(string message, int? code = null, bool unauthorized = false) : Exception(message)
{
    public int? Code { get; } = code;
    /// <summary>401: võti, allkiri, kellaaeg, IP või vale keskkond (demo/päris).</summary>
    public bool Unauthorized { get; } = unauthorized;
}

public sealed record EAccount(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("name_est")] string? NameEst,
    [property: JsonPropertyName("account_type_est")] string? TypeEst,
    [property: JsonPropertyName("balance_type")] string? BalanceType,
    [property: JsonPropertyName("is_valid")] bool? IsValid)
{
    public string Label => $"{Id} {NameEst}";
}

public sealed record EPurchaseArticle(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("name_est")] string? NameEst,
    [property: JsonPropertyName("accounts_id")] int? AccountsId,
    [property: JsonPropertyName("level")] int? Level);

public sealed record EBankAccount(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("account_name_est")] string? Name,
    [property: JsonPropertyName("account_no")] string? AccountNo,
    [property: JsonPropertyName("iban_code")] string? Iban,
    [property: JsonPropertyName("accounts_dimensions_id")] int? AccountsDimensionsId);

public sealed record EClient(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("code")] string? Code,
    [property: JsonPropertyName("is_supplier")] bool? IsSupplier,
    [property: JsonPropertyName("is_deleted")] bool? IsDeleted);

public sealed record EVatInfo(
    [property: JsonPropertyName("vat_number")] string? VatNumber,
    [property: JsonPropertyName("tax_refnumber")] string? TaxRefNumber);

/// <summary>Kanne panga reale: millega makse seotakse (ostuarve, müügiarve või konto).</summary>
public sealed record EDistribution(
    [property: JsonPropertyName("related_table")] string RelatedTable,
    [property: JsonPropertyName("related_id")] int RelatedId,
    [property: JsonPropertyName("amount")] decimal Amount,
    [property: JsonPropertyName("related_sub_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RelatedSubId = null)
{
    public static EDistribution PurchaseInvoice(int id, decimal amount) => new("purchase_invoices", id, amount);
    public static EDistribution SaleInvoice(int id, decimal amount) => new("sale_invoices", id, amount);
    public static EDistribution Account(int accountId, decimal amount, int? dimension = null) => new("accounts", accountId, amount, dimension);
}

/// <summary>
/// RIK-i e-arveldaja (e-Financials) REST API klient. Iga päring allkirjastatakse:
/// X-AUTH-KEY = avalik võti + ":" + BASE64(HMAC-SHA-384("võtme id:aeg:tee", parool)), aeg UTC sekundi täpsusega.
/// Tee on ilma hosti ja päringuparameetriteta, nt /v1/purchase_invoices.
/// Programm loob arved ja pangatehingud ning kinnitab need – deklaratsioone ta e-arveldajas ei esita.
/// </summary>
public sealed class EArveldajaClient
{
    public static readonly Uri Demo = new("https://demo-rmp-api.rik.ee/v1/");
    public static readonly Uri Live = new("https://rmp-api.rik.ee/v1/");

    static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    readonly HttpClient _http;
    readonly EArveldajaKey _key;
    readonly Uri _base;
    readonly TimeProvider _clock;

    public EArveldajaClient(HttpClient http, EArveldajaKey key, bool demo, TimeProvider? clock = null)
    {
        if (!key.IsComplete)
            throw new ArgumentException("e-arveldaja API võti on puudulik.", nameof(key));
        _http = http;
        _key = key;
        _base = demo ? Demo : Live;
        _clock = clock ?? TimeProvider.System;
    }

    public static string Sign(EArveldajaKey key, string queryTime, string path)
    {
        var data = Encoding.UTF8.GetBytes($"{key.KeyId}:{queryTime}:{path}");
        var mac = HMACSHA384.HashData(Encoding.UTF8.GetBytes(key.Password), data);
        return $"{key.PublicKey}:{Convert.ToBase64String(mac)}";
    }

    // ── Lugemine ──────────────────────────────────────────────────────────────

    public Task<EVatInfo> GetVatInfoAsync(CancellationToken ct = default) => SendAsync<EVatInfo>(HttpMethod.Get, "vat_info", null, ct);

    public Task<List<EAccount>> GetAccountsAsync(CancellationToken ct = default) => SendAsync<List<EAccount>>(HttpMethod.Get, "accounts", null, ct);

    public Task<List<EPurchaseArticle>> GetPurchaseArticlesAsync(CancellationToken ct = default) => SendAsync<List<EPurchaseArticle>>(HttpMethod.Get, "purchase_articles", null, ct);

    public Task<List<EBankAccount>> GetBankAccountsAsync(CancellationToken ct = default) => SendAsync<List<EBankAccount>>(HttpMethod.Get, "bank_accounts", null, ct);

    /// <summary>Ostuarve tarnija (kliendi) id – pangatehingul peab sama tarnija olema, muidu e-arveldaja ei kinnita.</summary>
    public async Task<int?> GetPurchaseInvoiceClientIdAsync(int id, CancellationToken ct = default) =>
        (await SendAsync<InvoiceHead>(HttpMethod.Get, $"purchase_invoices/{id}", null, ct)).ClientsId;

    sealed record InvoiceHead([property: JsonPropertyName("clients_id")] int? ClientsId);

    public async Task<List<EClient>> GetClientsAsync(CancellationToken ct = default)
    {
        var all = new List<EClient>();
        for (var page = 1; page <= 200; page++)
        {
            var result = await SendAsync<ClientPage>(HttpMethod.Get, $"clients?page={page}", null, ct);
            all.AddRange(result.Items ?? []);
            if (result.TotalPages is null || page >= result.TotalPages)
                break;
        }
        return all;
    }

    sealed record ClientPage(
        [property: JsonPropertyName("current_page")] int? CurrentPage,
        [property: JsonPropertyName("total_pages")] int? TotalPages,
        [property: JsonPropertyName("items")] List<EClient>? Items);

    // ── Kirjutamine ───────────────────────────────────────────────────────────

    /// <summary>Uus tarnija (kliendiregistris on tarnijad ja ostjad koos).</summary>
    public Task<int> CreateSupplierAsync(string name, string? regCode, string countryIso3, string? vatNumber, CancellationToken ct = default) =>
        CreateAsync("clients", new JsonObject
        {
            ["is_client"] = false,
            ["is_supplier"] = true,
            ["name"] = name,
            ["code"] = regCode,
            ["invoice_vat_no"] = vatNumber,
            ["cl_code_country"] = countryIso3,
            ["is_juridical_entity"] = true,
            ["is_physical_entity"] = false,
            ["is_member"] = false,
            ["send_invoice_to_email"] = false,
            ["send_invoice_to_accounting_email"] = false,
        }, ct);

    public Task<int> CreatePurchaseInvoiceAsync(JsonObject invoice, CancellationToken ct = default) => CreateAsync("purchase_invoices", invoice, ct);

    /// <summary>Arve fail (PDF või e-arve XML) e-arveldajasse arve juurde.</summary>
    public Task UploadPurchaseInvoiceFileAsync(int id, string fileName, byte[] content, CancellationToken ct = default) =>
        SendAsync<ApiResult>(HttpMethod.Put, $"purchase_invoices/{id}/document_user",
            new JsonObject { ["name"] = fileName, ["contents"] = Convert.ToBase64String(content) }, ct, checkCode: true);

    /// <summary>Kinnita (registreeri) ostuarve – alles siis tekib kanne.</summary>
    public Task RegisterPurchaseInvoiceAsync(int id, CancellationToken ct = default) =>
        SendAsync<ApiResult>(HttpMethod.Patch, $"purchase_invoices/{id}/register", null, ct, checkCode: true);

    public Task<int> CreateTransactionAsync(JsonObject transaction, CancellationToken ct = default) => CreateAsync("transactions", transaction, ct);

    /// <summary>Kinnita pangatehing, sidudes selle arve(te) või kontoga.</summary>
    public Task RegisterTransactionAsync(int id, IReadOnlyList<EDistribution> distributions, CancellationToken ct = default) =>
        SendAsync<ApiResult>(HttpMethod.Patch, $"transactions/{id}/register", JsonSerializer.SerializeToNode(distributions, Json), ct, checkCode: true);

    // ── Transport ─────────────────────────────────────────────────────────────

    sealed record ApiResult(
        [property: JsonPropertyName("code")] int? Code,
        [property: JsonPropertyName("messages")] List<string>? Messages,
        [property: JsonPropertyName("created_object_id")] int? CreatedObjectId);

    async Task<int> CreateAsync(string resource, JsonNode body, CancellationToken ct)
    {
        var result = await SendAsync<ApiResult>(HttpMethod.Post, resource, body, ct, checkCode: true);
        return result.CreatedObjectId ?? throw new EArveldajaException($"e-arveldaja ei tagastanud loodud kirje numbrit ({resource}).");
    }

    async Task<T> SendAsync<T>(HttpMethod method, string relative, JsonNode? body, CancellationToken ct, bool checkCode = false)
    {
        var uri = new Uri(_base, relative);
        var time = _clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.TryAddWithoutValidation("X-AUTH-QUERYTIME", time);
        request.Headers.TryAddWithoutValidation("X-AUTH-KEY", Sign(_key, time, uri.AbsolutePath));
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(Json), Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            throw new EArveldajaException($"{(_base == Demo ? "Demo" : "Päris")}-e-arveldaja ei tunne API võtit ära (401). Kontrolli, et võti on tehtud samas keskkonnas (demo-rmp.rik.ee või e-arveldaja.rik.ee), väärtused on õigetes lahtrites ja arvuti kell on õige. NB: 10 vigast katset 5 minutiga blokeerib ajutiselt.", unauthorized: true);
        if (!response.IsSuccessStatusCode)
            throw new EArveldajaException($"e-arveldaja vastas {(int)response.StatusCode}: {Messages(text)}");

        T? value;
        try { value = JsonSerializer.Deserialize<T>(text, Json); }
        catch (JsonException ex) { throw new EArveldajaException($"e-arveldaja vastus polnud loetav ({relative}): {ex.Message}"); }
        if (value is null)
            throw new EArveldajaException($"e-arveldaja vastus oli tühi ({relative}).");

        if (checkCode && value is ApiResult r && r.Code is { } code && code != 0)
            throw new EArveldajaException($"e-arveldaja keeldus: {string.Join(" ", r.Messages ?? [])}".Trim(), code);
        return value;
    }

    static string Messages(string text)
    {
        try
        {
            var node = JsonNode.Parse(text);
            if (node?["messages"] is JsonArray messages && messages.Count > 0)
                return string.Join(" ", messages.Select(m => m?.ToString()));
        }
        catch (JsonException) { }
        return text.Length > 300 ? text[..300] : text;
    }
}
