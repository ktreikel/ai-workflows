using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using InvoiceApp.Data;
using InvoiceCollector.EArveldaja;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Services;

public sealed record EArveldajaCatalog(
    IReadOnlyList<EAccount> Accounts,
    IReadOnlyList<EPurchaseArticle> Articles,
    IReadOnlyList<EBankAccount> BankAccounts);

public sealed record SendResult(int Sent, int Failed, IReadOnlyList<string> Messages);

/// <summary>
/// Ühendus RIK-i e-arveldajaga. Rakendus teeb automaatika (arved postist, pangaread, kontroll),
/// e-arveldaja peab raamatupidamist (pearaamat, aastaaruanne, KMD). Saadetakse ainult inimese
/// kinnitatud arved ja pangaread; iga saadetu id jäetakse meelde, et midagi topelt ei läheks.
/// </summary>
public sealed class EArveldajaService(
    IDbContextFactory<AppDbContext> dbFactory,
    IDataProtectionProvider protection,
    IHttpClientFactory http,
    IFileStore files,
    TimeProvider clock)
{
    public const string HttpClientName = "earveldaja";

    public const string DemoRefusal =
        "Demokeskkonda päris andmeid ei saadeta: RIK-i tingimuste järgi on demo andmed kõigile nähtavad. Proovi näidisarvega või ühenda päris e-arveldaja.";

    readonly IDataProtector _protector = protection.CreateProtector("Arved.EArveldaja.v1");
    readonly ConcurrentDictionary<Guid, (DateTimeOffset At, EArveldajaCatalog Catalog)> _catalogs = new();

    /// <summary>Pangarea liigid, mida saab otse kontole kirjendada (arveteta).</summary>
    public static readonly BankKind[] AccountKinds =
    [
        BankKind.TaxPayment, BankKind.BankFee, BankKind.Salary, BankKind.Dividend, BankKind.ExpenseReimbursement,
        BankKind.Mileage, BankKind.OwnerAccount, BankKind.PrivateOwed, BankKind.FringeBenefit,
        BankKind.ExpenseWithoutInvoice, BankKind.OtherIncome, BankKind.Interest, BankKind.Refund,
    ];

    // ── Ühendus ───────────────────────────────────────────────────────────────

    /// <summary>Salvesta võti ja kontrolli kohe, et see töötab. Vale võtit ei salvestata. Tagastab, kellega ühendati.</summary>
    public async Task<string> ConnectAsync(Guid organizationId, EArveldajaKey key, bool demo, CancellationToken ct = default)
    {
        if (!key.IsComplete)
            throw new InvalidOperationException("Sisesta kõik kolm: API võtme id, avalik võti ja parool.");
        key = new EArveldajaKey(key.KeyId.Trim(), key.PublicKey.Trim(), key.Password.Trim());
        EVatInfo info;
        try
        {
            info = await new EArveldajaClient(http.CreateClient(HttpClientName), key, demo, clock).GetVatInfoAsync(ct);
        }
        catch (EArveldajaException first) when (first.Unauthorized)
        {
            // Kõige sagedasem põhjus: võti on tehtud teises keskkonnas. Proovime ühe korra teist –
            // nii ei pea inimene teadma, kas ta oli demos või päris e-arveldajas.
            try
            {
                info = await new EArveldajaClient(http.CreateClient(HttpClientName), key, !demo, clock).GetVatInfoAsync(ct);
                demo = !demo;
            }
            catch (EArveldajaException second) when (second.Unauthorized)
            {
                throw new InvalidOperationException("Ühendus ei õnnestunud: ei demo- ega päris-e-arveldaja tunne seda võtit ära (401). Kontrolli, et ID, avalik võti ja parool on õigetes lahtrites ja täielikult kopeeritud (avalik võti on pikk ja lõpeb tavaliselt „=“-ga) ning et arvuti kell on õige. Oota enne uut katset 5 minutit.", second);
            }
            catch (Exception ex) when (ex is EArveldajaException or HttpRequestException or TaskCanceledException)
            {
                throw new InvalidOperationException($"Ühendus ei õnnestunud: {first.Message}", first);
            }
        }
        catch (Exception ex) when (ex is EArveldajaException or HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException($"Ühendus ei õnnestunud: {ex.Message}", ex);
        }

        var who = (demo ? "demo" : "päris") + (info.VatNumber is { Length: > 0 } v ? $", {v}" : "");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        org.EArveldajaKeyProtected = _protector.Protect(JsonSerializer.Serialize(key));
        org.EArveldajaDemo = demo;
        org.EArveldajaConnectedAs = who;
        await db.SaveChangesAsync(ct);
        _catalogs.TryRemove(organizationId, out _);
        return who;
    }

    public async Task DisconnectAsync(Guid organizationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        org.EArveldajaKeyProtected = null;
        org.EArveldajaConnectedAs = null;
        await db.SaveChangesAsync(ct);
        _catalogs.TryRemove(organizationId, out _);
    }

    public async Task<EArveldajaClient?> GetClientAsync(Guid organizationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == organizationId, ct);
        if (org?.EArveldajaKeyProtected is not { } protectedKey)
            return null;
        var key = JsonSerializer.Deserialize<EArveldajaKey>(_protector.Unprotect(protectedKey))!;
        return new EArveldajaClient(http.CreateClient(HttpClientName), key, org.EArveldajaDemo, clock);
    }

    /// <summary>Kontoplaan, ostuartiklid ja pangakontod (10 min vahemälus – neid ei muudeta tihti).</summary>
    public async Task<EArveldajaCatalog?> CatalogAsync(Guid organizationId, bool refresh = false, CancellationToken ct = default)
    {
        if (!refresh && _catalogs.TryGetValue(organizationId, out var cached) && clock.GetUtcNow() - cached.At < TimeSpan.FromMinutes(10))
            return cached.Catalog;
        var client = await GetClientAsync(organizationId, ct);
        if (client is null)
            return null;
        var catalog = new EArveldajaCatalog(
            (await client.GetAccountsAsync(ct)).Where(a => a.IsValid != false).OrderBy(a => a.Id).ToList(),
            (await client.GetPurchaseArticlesAsync(ct)).Where(a => a.AccountsId is not null).OrderBy(a => a.NameEst).ToList(),
            await client.GetBankAccountsAsync(ct));
        _catalogs[organizationId] = (clock.GetUtcNow(), catalog);
        return catalog;
    }

    // ── Kulukontod tarnija kaupa ──────────────────────────────────────────────

    public static string SupplierKey(Document doc) =>
        doc.Data.SupplierRegCode is { Length: > 0 } code
            ? "reg:" + new string(code.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant()
            : "nimi:" + BankMatcher.Fold(doc.Data.SupplierName ?? "").Trim();

    public async Task<Dictionary<string, SupplierCost>> SupplierCostsAsync(Guid organizationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.SupplierCosts.AsNoTracking().Where(s => s.OrganizationId == organizationId).ToDictionaryAsync(s => s.SupplierKey, ct);
    }

    public async Task SetSupplierCostAsync(Guid organizationId, Document doc, int purchaseArticleId, bool reverseChargeGoods, CancellationToken ct = default)
    {
        var catalog = await CatalogAsync(organizationId, ct: ct) ?? throw new InvalidOperationException("e-arveldaja pole ühendatud.");
        var article = catalog.Articles.FirstOrDefault(a => a.Id == purchaseArticleId)
                      ?? throw new InvalidOperationException("Sellist ostuartiklit e-arveldajas pole.");
        var key = SupplierKey(doc);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.SupplierCosts.FirstOrDefaultAsync(s => s.OrganizationId == organizationId && s.SupplierKey == key, ct);
        if (row is null)
        {
            row = new SupplierCost { OrganizationId = organizationId, SupplierKey = key, SupplierName = Cut(doc.Data.SupplierName ?? key, 200) };
            db.SupplierCosts.Add(row);
        }
        row.PurchaseArticleId = article.Id;
        row.AccountId = article.AccountsId!.Value;
        row.ReverseChargeGoods = reverseChargeGoods;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// AI pakub kulukonto tarnijatele, kellel seda veel pole. Ei salvesta – inimene kinnitab
    /// (seejärel jääb valik tarnija kaupa meelde ja AI-d pole enam vaja).
    /// </summary>
    public async Task<IReadOnlyList<CostSuggestion>> SuggestCostsAsync(Guid organizationId, IEnumerable<Document> documents, InvoiceCollector.Ai.IStructuredAi ai, CancellationToken ct = default)
    {
        var catalog = await CatalogAsync(organizationId, ct: ct) ?? throw new InvalidOperationException("e-arveldaja pole ühendatud.");
        var known = await SupplierCostsAsync(organizationId, ct);
        string company;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
            company = (await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == organizationId, ct)).Name;

        var suppliers = documents
            .Where(d => d.Direction == InvoiceDirection.Purchase && !known.ContainsKey(SupplierKey(d)))
            .GroupBy(SupplierKey)
            .Select(g => g.First())
            .Select(d => new CostSupplier(SupplierKey(d), d.Data.SupplierName ?? "?", d.Data.SupplierCountry,
                string.IsNullOrWhiteSpace(d.Data.Notes) ? null : Cut(d.Data.Notes, 200), d.Data.TotalAmount, d.Data.Currency))
            .ToList();
        return await CostAiAdvisor.SuggestAsync(ai, company, suppliers, catalog.Articles, ct);
    }

    // ── Pangarea liik → konto ─────────────────────────────────────────────────

    public async Task<Dictionary<BankKind, int>> KindAccountsAsync(Guid organizationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var json = await db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.EArveldajaKindAccountsJson).FirstOrDefaultAsync(ct);
        return json is null ? [] : JsonSerializer.Deserialize<Dictionary<BankKind, int>>(json) ?? [];
    }

    public async Task SetKindAccountAsync(Guid organizationId, BankKind kind, int? accountId, CancellationToken ct = default)
    {
        if (!AccountKinds.Contains(kind))
            throw new InvalidOperationException("Selle liigi pangarida seotakse arvega, mitte kontoga.");
        var map = await KindAccountsAsync(organizationId, ct);
        if (accountId is { } id)
            map[kind] = id;
        else
            map.Remove(kind);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        org.EArveldajaKindAccountsJson = JsonSerializer.Serialize(map);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Soovitus Eesti standardkontoplaani järgi (e-arveldaja vaikekontoplaan) – ainult kui selline konto on olemas.
    /// Inimene kinnitab; kontonumbrid võivad ettevõtteti erineda.
    /// </summary>
    public static int? SuggestAccount(BankKind kind, IReadOnlyList<EAccount> accounts)
    {
        int? ById(int id) => accounts.Any(a => a.Id == id) ? id : null;
        int? ByName(params string[] words) => accounts.FirstOrDefault(a => a.NameEst is { } n && words.All(w => BankMatcher.Fold(n).Contains(w, StringComparison.Ordinal)))?.Id;
        return kind switch
        {
            BankKind.TaxPayment => ById(1516) ?? ByName("ettemaksukonto"),
            BankKind.Dividend => ById(2650) ?? ByName("dividendi"),
            BankKind.OwnerAccount or BankKind.ExpenseReimbursement or BankKind.Mileage => ById(2110) ?? ByName("omanik"),
            BankKind.BankFee => ByName("pangateenus") ?? ByName("panga", "kulu"),
            BankKind.Salary => ByName("tootasu", "volg") ?? ByName("volad", "tootajatele"),
            BankKind.Interest => ByName("intressitulu") ?? ByName("intressi", "tulu"),
            _ => null,
        };
    }

    // ── Saatmine ──────────────────────────────────────────────────────────────

    /// <summary>Saada kuu kinnitatud ostuarved, mida veel saadetud pole.</summary>
    public async Task<SendResult> SendPurchasesAsync(Guid organizationId, Period period, CancellationToken ct = default)
    {
        await RefuseDemoAsync(organizationId, ct);
        var client = await GetClientAsync(organizationId, ct) ?? throw new InvalidOperationException("e-arveldaja pole ühendatud.");
        // KM käsitlus e-arveldaja ettevõtte järgi – see on raamatupidamine (demofirmal KMKR-i pole).
        var vatRegistered = (await client.GetVatInfoAsync(ct)).VatNumber is { Length: > 0 };
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var docs = await db.Documents
            .Where(d => d.OrganizationId == organizationId && d.Status == DocumentStatus.Confirmed && d.Direction == InvoiceDirection.Purchase
                        && d.EArveldajaId == null && d.AccountingDate >= period.From && d.AccountingDate <= period.ToInclusive)
            .OrderBy(d => d.AccountingDate)
            .ToListAsync(ct);
        if (docs.Count == 0)
            return new SendResult(0, 0, ["Saata pole midagi: kõik kinnitatud ostuarved on juba e-arveldajas."]);

        var costs = await db.SupplierCosts.AsNoTracking().Where(s => s.OrganizationId == organizationId).ToDictionaryAsync(s => s.SupplierKey, ct);
        var articles = docs.Any(d => d.PurchaseArticleId is not null || d.Lines.Any(l => l.PurchaseArticleId is not null))
            ? (await CatalogAsync(organizationId, ct: ct))?.Articles ?? []
            : [];
        List<EClient>? suppliers = null;
        int sent = 0, failed = 0;
        var messages = new List<string>();

        foreach (var doc in docs)
        {
            var label = $"{doc.Data.SupplierName} {doc.Data.InvoiceNumber}";
            var (lines, cost, costProblem) = CostsOf(doc, costs.GetValueOrDefault(SupplierKey(doc)), articles);
            if (costProblem is not null)
            {
                doc.EArveldajaError = costProblem;
                failed++;
                continue;
            }
            try
            {
                suppliers ??= await client.GetClientsAsync(ct);
                var clientId = await SupplierIdAsync(client, suppliers, doc, ct);
                var booking = new PurchaseBooking(
                    clientId, doc.Data.SupplierName ?? "", doc.Data.InvoiceNumber ?? "",
                    doc.Data.InvoiceDate ?? doc.AccountingDate, doc.AccountingDate,
                    doc.Data.Currency ?? "EUR", doc.EurRate,
                    doc.Data.NetAmount ?? 0, doc.Data.VatAmount ?? 0, doc.Data.TotalAmount ?? 0,
                    doc.Vat().Treatment, cost!,
                    CompanyVatRegistered: vatRegistered,
                    Title: $"{doc.Data.SupplierName} arve {doc.Data.InvoiceNumber}",
                    Lines: lines);
                var (invoice, refusal) = PurchaseInvoiceMapper.Map(booking);
                if (invoice is null)
                {
                    doc.EArveldajaError = refusal;
                    failed++;
                    continue;
                }

                // Id salvestatakse kohe pärast loomist: kui faili lisamine või kinnitamine ebaõnnestub,
                // ei looda järgmisel korral teist arvet – inimene lõpetab selle e-arveldajas.
                doc.EArveldajaId = await client.CreatePurchaseInvoiceAsync(invoice, ct);
                doc.EArveldajaError = null;
                await db.SaveChangesAsync(ct);

                var data = await files.ReadAsync(doc.StoragePath, ct);
                await client.UploadPurchaseInvoiceFileAsync(doc.EArveldajaId.Value, doc.FileName, data, ct);
                await client.RegisterPurchaseInvoiceAsync(doc.EArveldajaId.Value, ct);
                sent++;
            }
            catch (Exception ex) when (ex is EArveldajaException or HttpRequestException or TaskCanceledException or IOException)
            {
                doc.EArveldajaError = Cut(doc.EArveldajaId is null ? ex.Message : $"Arve loodi (nr {doc.EArveldajaId}), aga jäi kinnitamata: {ex.Message}", 500);
                messages.Add($"{label}: {doc.EArveldajaError}");
                failed++;
            }
            await db.SaveChangesAsync(ct);
        }
        return new SendResult(sent, failed, messages);
    }

    /// <summary>
    /// Kulukontod: rea oma → arve oma → tarnija vaikimisi. Tagastab read (või null, kui arvet pole jagatud),
    /// arve põhikonto ja probleemi, kui mõnele reale konto puudub.
    /// </summary>
    public static (IReadOnlyList<BookingLine>? Lines, CostAccount? Cost, string? Problem) CostsOf(
        Document doc, SupplierCost? supplier, IReadOnlyList<EPurchaseArticle> articles)
    {
        var goods = supplier?.ReverseChargeGoods ?? false;
        CostAccount? Article(int id) =>
            articles.FirstOrDefault(a => a.Id == id) is { AccountsId: { } account } a ? new CostAccount(a.Id, account, goods) : null;

        CostAccount? main = doc.PurchaseArticleId is { } own
            ? Article(own)
            : supplier is null ? null : new CostAccount(supplier.PurchaseArticleId, supplier.AccountId, goods);
        if (doc.PurchaseArticleId is not null && main is null)
            return (null, null, "Arvele valitud kulukontot e-arveldajas enam pole – vali uus.");

        if (doc.Lines.Count == 0)
            return main is null ? (null, null, "Vali kulukonto (ostuartikkel).") : (null, main, null);

        var lines = new List<BookingLine>();
        foreach (var l in doc.Lines.OrderBy(l => l.Position))
        {
            var cost = l.PurchaseArticleId is { } id ? Article(id) : main;
            if (cost is null)
                return (null, null, l.PurchaseArticleId is null
                    ? "Vali kulukonto (ostuartikkel) tarnijale või igale reale."
                    : $"Rea „{l.Description}“ kulukontot e-arveldajas enam pole – vali uus.");
            lines.Add(new BookingLine(l.Description, l.Net, l.VatRate, l.Vat, cost));
        }
        return (lines, main ?? lines[0].Cost, null);
    }

    async Task<int> SupplierIdAsync(EArveldajaClient client, List<EClient> suppliers, Document doc, CancellationToken ct)
    {
        var code = doc.Data.SupplierRegCode is { Length: > 0 } c ? new string(c.Where(char.IsLetterOrDigit).ToArray()) : null;
        var name = doc.Data.SupplierName ?? throw new EArveldajaException("Tarnija nimi puudub.");
        var existing = suppliers.Where(s => s.IsDeleted != true)
            .FirstOrDefault(s => code is not null && s.Code is { } sc && string.Equals(new string(sc.Where(char.IsLetterOrDigit).ToArray()), code, StringComparison.OrdinalIgnoreCase))
            ?? suppliers.Where(s => s.IsDeleted != true).FirstOrDefault(s => s.Name is { } n && BankMatcher.SameName(n, name));
        if (existing is not null)
            return existing.Id;

        var country = PurchaseInvoiceMapper.Country3(doc.Data.SupplierCountry)
                      ?? throw new EArveldajaException($"Tarnija riigikoodi „{doc.Data.SupplierCountry}“ ei tunne – lisa tarnija e-arveldajas käsitsi.");
        if (country == "EST" && code is null)
            throw new EArveldajaException("Eesti tarnija registrikood puudub (e-arveldaja nõuab seda). Ava arve, lisa registrikood ja saada uuesti.");
        var id = await client.CreateSupplierAsync(Cut(name, 200), code, country, doc.Data.SupplierVatNumber, ct);
        suppliers.Add(new EClient(id, name, code, true, false));
        return id;
    }

    /// <summary>Saada kuu kinnitatud pangaread ja seo need arvete või kontodega.</summary>
    public async Task<SendResult> SendBankAsync(Guid organizationId, Period period, CancellationToken ct = default)
    {
        await RefuseDemoAsync(organizationId, ct);
        var client = await GetClientAsync(organizationId, ct) ?? throw new InvalidOperationException("e-arveldaja pole ühendatud.");
        var catalog = await CatalogAsync(organizationId, ct: ct) ?? throw new InvalidOperationException("e-arveldaja pole ühendatud.");
        var kindAccounts = await KindAccountsAsync(organizationId, ct);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.BankTransactions
            .Where(t => t.OrganizationId == organizationId && t.Confirmed && t.EArveldajaId == null
                        && t.BookingDate >= period.From && t.BookingDate <= period.ToInclusive)
            .OrderBy(t => t.BookingDate)
            .ToListAsync(ct);
        var docIds = rows.Where(r => r.DocumentId is not null).Select(r => r.DocumentId!.Value).ToList();
        var docs = await db.Documents.AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);

        int sent = 0, failed = 0;
        var messages = new List<string>();
        foreach (var tx in rows)
        {
            var (distribution, problem) = Distribution(tx, docs, kindAccounts);
            var bank = catalog.BankAccounts.FirstOrDefault(b => Camt053Reader.Normalize(b.Iban ?? b.AccountNo) == tx.AccountIban);
            problem ??= bank?.AccountsDimensionsId is null ? $"Pangakontot {tx.AccountIban} e-arveldajas pole – lisa see seal (Seadistused → Pangakontod)." : null;
            if (problem is not null || distribution is null)
            {
                tx.EArveldajaError = problem;
                if (problem is not null) failed++;
                continue;
            }
            try
            {
                // Arvega sidumisel peab tehingul olema sama tarnija/ostja, mis arvel ("buyer or supplier is missing").
                int? clientId = distribution.RelatedTable == "purchase_invoices"
                    ? await client.GetPurchaseInvoiceClientIdAsync(distribution.RelatedId, ct)
                    : null;
                tx.EArveldajaId = await client.CreateTransactionAsync(new JsonObject
                {
                    ["clients_id"] = clientId,
                    ["accounts_dimensions_id"] = bank!.AccountsDimensionsId,
                    ["type"] = tx.Amount > 0 ? "D" : "C",      // D = laekumine, C = väljaminek (e-arveldaja)
                    ["amount"] = Math.Abs(tx.Amount),
                    ["cl_currencies_id"] = tx.Currency,
                    ["date"] = tx.BookingDate.ToString("yyyy-MM-dd"),
                    ["description"] = Cut(tx.Description ?? tx.CounterpartyName ?? BankService.Label(tx.Kind), 500),
                    ["bank_account_name"] = tx.CounterpartyName is { } n ? Cut(n, 200) : null,
                    ["bank_account_no"] = tx.CounterpartyIban,
                    ["ref_number"] = tx.Reference is { } r ? Cut(r, 20) : null,
                }, ct);
                tx.EArveldajaError = null;
                await db.SaveChangesAsync(ct);
                await client.RegisterTransactionAsync(tx.EArveldajaId.Value, [distribution], ct);
                sent++;
            }
            catch (Exception ex) when (ex is EArveldajaException or HttpRequestException or TaskCanceledException)
            {
                tx.EArveldajaError = Cut(tx.EArveldajaId is null ? ex.Message : $"Tehing loodi (nr {tx.EArveldajaId}), aga jäi kinnitamata: {ex.Message}", 500);
                messages.Add($"{tx.BookingDate:dd.MM} {tx.CounterpartyName}: {tx.EArveldajaError}");
                failed++;
            }
            await db.SaveChangesAsync(ct);
        }
        return new SendResult(sent, failed, messages);
    }

    async Task RefuseDemoAsync(Guid organizationId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.Organizations.AsNoTracking().AnyAsync(o => o.Id == organizationId && o.EArveldajaDemo, ct))
            throw new InvalidOperationException(DemoRefusal);
    }

    /// <summary>
    /// Demo läbimäng ainult väljamõeldud andmetega: näidistarnija, näidisarve (PDF), kinnitamine,
    /// pangatehing ja selle sidumine arvega. Sinu arveid, nimesid ega kontonumbreid ei saadeta.
    /// </summary>
    public async Task<string> SendDemoSampleAsync(Guid organizationId, CancellationToken ct = default)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            if (!await db.Organizations.AsNoTracking().AnyAsync(o => o.Id == organizationId && o.EArveldajaDemo, ct))
                throw new InvalidOperationException("Näidisarvet saadetakse ainult demokeskkonda.");
        }
        var client = await GetClientAsync(organizationId, ct) ?? throw new InvalidOperationException("e-arveldaja pole ühendatud.");
        var catalog = await CatalogAsync(organizationId, refresh: true, ct) ?? throw new InvalidOperationException("e-arveldaja pole ühendatud.");
        var article = catalog.Articles.FirstOrDefault(a => a.NameEst is { } n && BankMatcher.Fold(n).Contains("kulu", StringComparison.Ordinal))
                      ?? catalog.Articles.FirstOrDefault()
                      ?? throw new InvalidOperationException("Demofirmal pole ühtegi ostuartiklit.");
        var bank = catalog.BankAccounts.FirstOrDefault(b => b.AccountsDimensionsId is not null)
                   ?? throw new InvalidOperationException("Demofirmal pole pangakontot. Lisa demos väljamõeldud pangakonto (Seadistused → Üldised seadistused → Pangakontod).");

        try
        {
            var vatRegistered = (await client.GetVatInfoAsync(ct)).VatNumber is { Length: > 0 };
            var now = clock.GetUtcNow();
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            var number = DemoSample.Number(now);
            var vat = vatRegistered ? Math.Round(DemoSample.Net * 0.24m, 2) : 0m;

            // Alati väljamõeldud tarnija (mitte demofirma suvaline olemasolev, nt Maksu- ja Tolliamet);
            // e-arveldaja nõuab Eesti ettevõttele registrikoodi (kontrollnumbriga).
            var suppliers = await client.GetClientsAsync(ct);
            var existing = suppliers.FirstOrDefault(c => c.IsDeleted != true && c.Name == DemoSample.Supplier);
            var supplierName = existing?.Name ?? DemoSample.Supplier;
            var supplierId = existing?.Id ?? await client.CreateSupplierAsync(DemoSample.Supplier, DemoSample.RegCode, "EST", null, ct);

            var (invoice, refusal) = PurchaseInvoiceMapper.Map(new PurchaseBooking(
                supplierId, supplierName, number, today, today, "EUR", null,
                DemoSample.Net, vat, DemoSample.Net + vat,
                vatRegistered ? VatTreatment.DomesticInputVat : VatTreatment.NoVat,
                new CostAccount(article.Id, article.AccountsId!.Value), vatRegistered, "Testteenus"));
            if (invoice is null)
                throw new InvalidOperationException(refusal);

            var invoiceId = await client.CreatePurchaseInvoiceAsync(invoice, ct);
            await client.UploadPurchaseInvoiceFileAsync(invoiceId, $"{number}.pdf", DemoSample.Pdf(supplierName, number, today, DemoSample.Net, vat), ct);
            await client.RegisterPurchaseInvoiceAsync(invoiceId, ct);

            var txId = await client.CreateTransactionAsync(new JsonObject
            {
                ["clients_id"] = supplierId,
                ["accounts_dimensions_id"] = bank.AccountsDimensionsId,
                ["type"] = "C",
                ["amount"] = DemoSample.Net + vat,
                ["cl_currencies_id"] = "EUR",
                ["date"] = today.ToString("yyyy-MM-dd"),
                ["description"] = $"Näidisarve {number} tasumine",
                ["bank_account_name"] = supplierName,
            }, ct);
            await client.RegisterTransactionAsync(txId, [EDistribution.PurchaseInvoice(invoiceId, DemoSample.Net + vat)], ct);

            return $"Näidisarve {number} tarnijalt {supplierName} ({(DemoSample.Net + vat).ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("et-EE"))} €) on demos ostuarvete all kinnitatud, PDF juures, ja tasumine on sellega seotud (ostuarve nr {invoiceId}, tehing nr {txId}).";
        }
        catch (Exception ex) when (ex is EArveldajaException or HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException($"Näidisarve saatmine ebaõnnestus: {ex.Message}", ex);
        }
    }

    /// <summary>Millega pangarida e-arveldajas seotakse. (null, null) = ei saadeta (nt oma kontode vahel).</summary>
    public static (EDistribution? Distribution, string? Problem) Distribution(BankTransaction tx, IReadOnlyDictionary<Guid, Document> docs, IReadOnlyDictionary<BankKind, int> kindAccounts)
    {
        var amount = Math.Abs(tx.Amount);
        switch (tx.Kind)
        {
            case BankKind.PurchaseInvoice:
                if (tx.DocumentId is not { } id || !docs.TryGetValue(id, out var doc))
                    return (null, "Seotud arvet ei leitud.");
                return doc.EArveldajaId is { } eid
                    ? (EDistribution.PurchaseInvoice(eid, amount), null)
                    : (null, "Saada enne arve e-arveldajasse.");
            case BankKind.ExpenseReimbursement when tx.DocumentId is { } rid && docs.TryGetValue(rid, out var paidDoc) && paidDoc.EArveldajaId is { } reid:
                // Omanik maksis arve ise – firma makse omanikule tasub selle arve.
                return (EDistribution.PurchaseInvoice(reid, amount), null);
            case BankKind.SalesInvoice:
                return (null, "Müügiarve laekumise seo e-arveldajas (müügiarved koostatakse seal).");
            case BankKind.OwnTransfer:
                return (null, "Oma kontode vaheline ülekanne – kirjenda e-arveldajas.");
            case BankKind.Unexplained:
                return (null, "Pangarida on selgitamata.");
            default:
                return kindAccounts.TryGetValue(tx.Kind, out var account)
                    ? (EDistribution.Account(account, amount), null)
                    : (null, $"Vali konto liigile „{BankService.Label(tx.Kind)}“.");
        }
    }

    static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
