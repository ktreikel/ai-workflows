using Anthropic;
using InvoiceApp.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Services;

/// <summary>
/// Ettevõtte seaded: nimi, registrikood ja Claude'i API võti.
/// API võti krüpteeritakse ASP.NET Data Protectioniga (võtmed on kasutaja andmekaustas,
/// Windowsis lisaks DPAPI-ga kaitstud). Võtit ei kuvata kunagi tagasi – ainult viimased märgid.
/// </summary>
public sealed class OrganizationSettings(IDbContextFactory<AppDbContext> dbFactory, IDataProtectionProvider protection)
{
    readonly IDataProtector _protector = protection.CreateProtector("Arved.AnthropicApiKey.v1");

    public async Task<Organization?> GetAsync(Guid organizationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == organizationId, ct);
    }

    public async Task UpdateCompanyAsync(Guid organizationId, string name, string regCode, string? vatNumber, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        org.Name = name.Trim();
        org.RegCode = regCode.Trim();
        org.VatNumber = string.IsNullOrWhiteSpace(vatNumber) ? null : vatNumber.Trim().ToUpperInvariant();
        await db.SaveChangesAsync(ct);
    }

    public async Task SetAccountantEmailAsync(Guid organizationId, string? email, CancellationToken ct = default)
    {
        var e = email?.Trim();
        if (!string.IsNullOrEmpty(e) && !MimeKit.MailboxAddress.TryParse(e, out _))
            throw new InvalidOperationException("Vigane e-posti aadress.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        org.AccountantEmail = string.IsNullOrEmpty(e) ? null : e;
        await db.SaveChangesAsync(ct);
    }

    public async Task SetAutoAiBankAsync(Guid organizationId, bool enabled, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        org.AutoAiBank = enabled;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Ettemaksukonto viitenumber (ainult numbrid, kontrollnumber 7-3-1 meetodil).</summary>
    public async Task SetTaxReferenceAsync(Guid organizationId, string? reference, CancellationToken ct = default)
    {
        var r = new string((reference ?? "").Where(char.IsAsciiDigit).ToArray());
        if (r.Length > 0 && !IsValidReference(r))
            throw new InvalidOperationException("Viitenumber ei ole korrektne (kontrollnumber ei klapi). Vaata see e-MTA-st: Maksukonto → Ettemaksukonto.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        org.TaxReferenceNumber = r.Length == 0 ? null : r;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Eesti viitenumbri kontroll (kaalud 7, 3, 1 paremalt vasakule).</summary>
    public static bool IsValidReference(string r)
    {
        if (r.Length is < 2 or > 20 || !r.All(char.IsAsciiDigit))
            return false;
        int[] w = [7, 3, 1];
        var body = r[..^1];
        var sum = 0;
        for (var i = 0; i < body.Length; i++)
            sum += (body[body.Length - 1 - i] - '0') * w[i % 3];
        return (10 - sum % 10) % 10 == r[^1] - '0';
    }

    /// <summary>Salvesta (või tühja väärtusega kustuta) Claude'i API võti.</summary>
    public async Task SetApiKeyAsync(Guid organizationId, string? apiKey, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);

        var key = apiKey?.Trim();
        org.AnthropicApiKeyProtected = string.IsNullOrEmpty(key) ? null : _protector.Protect(key);
        org.AnthropicApiKeyHint = string.IsNullOrEmpty(key) ? null : "…" + key[^Math.Min(4, key.Length)..];
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Mudelipakkuja, mudel ja (oma serveri puhul) aadress.</summary>
    public async Task SetProviderAsync(Guid organizationId, AiProvider provider, string? model, string? baseUrl, CancellationToken ct = default)
    {
        if (provider == AiProvider.Custom)
        {
            if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new InvalidOperationException("Serveri aadress peab olema kujul https://server.ee/v1");
            if (uri.Scheme == "http" && !uri.IsLoopback)
                throw new InvalidOperationException("Võrgus asuva serveriga suhtle ainult üle https – arved on konfidentsiaalsed.");
        }
        if (provider != AiProvider.Claude && string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException("Sisesta mudeli nimi.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        org.AiProvider = provider;
        org.AiModel = string.IsNullOrWhiteSpace(model) ? null : model.Trim();
        org.AiBaseUrl = provider == AiProvider.Custom ? baseUrl!.Trim().TrimEnd('/') : null;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>OpenAI või oma serveri võti (tühi = kustuta).</summary>
    public async Task SetOpenAiKeyAsync(Guid organizationId, string? apiKey, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        var key = apiKey?.Trim();
        org.OpenAiApiKeyProtected = string.IsNullOrEmpty(key) ? null : _protector.Protect(key);
        org.OpenAiApiKeyHint = string.IsNullOrEmpty(key) ? null : "…" + key[^Math.Min(4, key.Length)..];
        await db.SaveChangesAsync(ct);
    }

    public string? GetOpenAiKey(Organization org)
    {
        if (org.OpenAiApiKeyProtected is { } protectedKey)
        {
            try { return _protector.Unprotect(protectedKey); }
            catch (System.Security.Cryptography.CryptographicException) { return null; }
        }
        return org.AiProvider == AiProvider.OpenAi && Environment.GetEnvironmentVariable("OPENAI_API_KEY") is { Length: > 0 } env ? env : null;
    }

    /// <summary>Kas valitud pakkuja on kasutusvalmis (võti/aadress olemas)?</summary>
    public bool IsReady(Organization org) => org.AiProvider switch
    {
        AiProvider.Claude => GetApiKey(org) is not null,
        AiProvider.OpenAi => GetOpenAiKey(org) is not null && org.AiModel is not null,
        AiProvider.Custom => org.AiBaseUrl is not null && org.AiModel is not null,
        _ => false,
    };

    /// <summary>Ettevõtte võti; kui seadetes pole, siis keskkonnamuutuja ANTHROPIC_API_KEY (arendajatele).</summary>
    public string? GetApiKey(Organization org)
    {
        if (org.AnthropicApiKeyProtected is { } protectedKey)
        {
            try { return _protector.Unprotect(protectedKey); }
            catch (System.Security.Cryptography.CryptographicException) { return null; } // võtmed vahetunud – tuleb uuesti sisestada
        }
        return Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") is { Length: > 0 } env ? env : null;
    }
}

/// <summary>Annab iga ettevõtte jaoks arvete lugeja tema valitud mudeli ja võtmega.</summary>
public interface IExtractorFactory
{
    IInvoiceExtractor Create(Organization organization);
}

public sealed class ExtractorFactory(OrganizationSettings settings, IHttpClientFactory httpClients) : IExtractorFactory
{
    public const string HttpClientName = "llm";

    /// <summary>E-arve (XML) loetakse koodiga; AI ainult siis, kui e-arvet pole.</summary>
    public IInvoiceExtractor Create(Organization organization) =>
        new InvoiceCollector.EInvoice.EInvoiceFirstExtractor(() => CreateAi(organization));

    /// <summary>Ainult AI osa (testid kontrollivad pakkuja valikut).</summary>
    public IInvoiceExtractor CreateAi(Organization organization) => organization.AiProvider switch
    {
        AiProvider.OpenAi => new OpenAiCompatibleExtractor(httpClients.CreateClient(HttpClientName), new OpenAiOptions
        {
            Model = organization.AiModel ?? throw new InvoiceExtractionException("OpenAI mudeli nimi puudub – vaata Seaded."),
            ApiKey = settings.GetOpenAiKey(organization) ?? throw new InvoiceExtractionException("OpenAI API võti puudub – vaata Seaded."),
            SendPdf = true,
        }),
        AiProvider.Custom => new OpenAiCompatibleExtractor(httpClients.CreateClient(HttpClientName), new OpenAiOptions
        {
            Model = organization.AiModel ?? throw new InvoiceExtractionException("Mudeli nimi puudub – vaata Seaded."),
            BaseUrl = organization.AiBaseUrl ?? throw new InvoiceExtractionException("Serveri aadress puudub – vaata Seaded."),
            ApiKey = settings.GetOpenAiKey(organization),
            SendPdf = false,   // tekst võetakse välja siin arvutis
        }),
        _ => new ClaudeInvoiceExtractor(
            new AnthropicClient { ApiKey = settings.GetApiKey(organization) ?? throw new InvoiceExtractionException("Claude'i API võti puudub – lisa see lehel Seaded.") },
            new ExtractorOptions { Model = organization.AiModel ?? new ExtractorOptions().Model }),
    };
}

/// <summary>Struktureeritud AI (pangaread, kulukontod) sama pakkuja ja võtmega, mis arvete lugemisel.</summary>
public interface IStructuredAiFactory
{
    /// <summary>null = AI pole seadistatud (võti puudub).</summary>
    InvoiceCollector.Ai.IStructuredAi? Create(Organization organization);
}

public sealed class StructuredAiFactory(OrganizationSettings settings, IHttpClientFactory httpClients) : IStructuredAiFactory
{
    public InvoiceCollector.Ai.IStructuredAi? Create(Organization organization)
    {
        switch (organization.AiProvider)
        {
            case AiProvider.OpenAi:
                return organization.AiModel is { } m && settings.GetOpenAiKey(organization) is { } key
                    ? new InvoiceCollector.Ai.OpenAiStructuredAi(httpClients.CreateClient(ExtractorFactory.HttpClientName), new OpenAiOptions { Model = m, ApiKey = key })
                    : null;
            case AiProvider.Custom:
                return organization.AiModel is { } cm && organization.AiBaseUrl is { } url
                    ? new InvoiceCollector.Ai.OpenAiStructuredAi(httpClients.CreateClient(ExtractorFactory.HttpClientName), new OpenAiOptions { Model = cm, BaseUrl = url, ApiKey = settings.GetOpenAiKey(organization) })
                    : null;
            default:
                return settings.GetApiKey(organization) is { } claudeKey
                    ? new InvoiceCollector.Ai.ClaudeStructuredAi(new Anthropic.AnthropicClient { ApiKey = claudeKey }, organization.AiModel ?? new ExtractorOptions().Model)
                    : null;
        }
    }
}
