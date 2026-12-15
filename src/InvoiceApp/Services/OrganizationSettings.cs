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

/// <summary>Annab iga ettevõtte jaoks Claude'i lugeja tema enda API võtmega.</summary>
public interface IExtractorFactory
{
    IInvoiceExtractor Create(Organization organization);
}

public sealed class ClaudeExtractorFactory(OrganizationSettings settings) : IExtractorFactory
{
    public IInvoiceExtractor Create(Organization organization)
    {
        var key = settings.GetApiKey(organization)
            ?? throw new InvoiceExtractionException("Claude'i API võti puudub – lisa see lehel Seaded.");
        return new ClaudeInvoiceExtractor(new AnthropicClient { ApiKey = key }, new ExtractorOptions());
    }
}
