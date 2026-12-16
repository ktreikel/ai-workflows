using System.Text;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Requests;
using Google.Apis.Gmail.v1;
using Google.Apis.Json;
using Google.Apis.Util.Store;
using InvoiceApp.Data;
using InvoiceCollector.Gmail;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Services;

/// <summary>
/// Gmaili ühendus ühe ettevõtte jaoks.
///
/// Iga kasutaja loob OMA Google Cloudi projekti ja Desktop OAuth clienti (docs/arved-postist.md) ning laeb selle JSON-i
/// seadetesse. Nii on rakendus Google'i jaoks „sinu enda rakendus“ – ei vaja Google'i kontrolli ega auditit.
///
/// Voog: /google/connect → Google'i sisselogimine → /google/callback?code=… → token krüpteeritult andmebaasi.
/// Õigus: AINULT gmail.readonly (lugemine). Rakendus ei saa kirju saata, muuta ega kustutada.
/// </summary>
public sealed class GoogleConnection(IDbContextFactory<AppDbContext> dbFactory, IDataProtectionProvider protection)
{
    /// <summary>Lugemine (import) + mustandid (kiri raamatupidajale). Saatmist kood ei tee kunagi.</summary>
    public static readonly string[] Scopes = [GmailService.Scope.GmailReadonly, GmailService.Scope.GmailCompose];

    public static readonly string[] DefaultKeywords = ["arve", "invoice", "kviitung", "receipt", "kreeditarve"];

    readonly IDataProtector _protector = protection.CreateProtector("Arved.Google.v1");

    // ── Seadistus ────────────────────────────────────────────────────────────

    /// <summary>Kontrollib, et see on Desktop clienti JSON, ja salvestab krüpteeritult.</summary>
    public async Task SaveClientSecretsAsync(Guid organizationId, string json, CancellationToken ct = default)
    {
        ClientSecrets secrets;
        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            secrets = (await GoogleClientSecrets.FromStreamAsync(stream, ct)).Secrets;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException("See ei ole Google'i OAuth clienti JSON-fail (client_secret_….json).", ex);
        }

        if (string.IsNullOrEmpty(secrets.ClientId) || string.IsNullOrEmpty(secrets.ClientSecret))
            throw new InvalidOperationException("Failis puudub client_id või client_secret.");
        if (!json.Contains("\"installed\"", StringComparison.Ordinal))
            throw new InvalidOperationException("Vali Google Cloudis clienti tüübiks „Desktop app“ (mitte „Web application“).");

        await UpdateAsync(organizationId, org =>
        {
            org.GoogleClientSecretsProtected = _protector.Protect(json);
            org.GoogleTokenProtected = null;   // uus client → vana token ei kehti
            org.GoogleAccountEmail = null;
        }, ct);
    }

    public Task DisconnectAsync(Guid organizationId, bool forgetClient = false, CancellationToken ct = default) =>
        UpdateAsync(organizationId, org =>
        {
            org.GoogleTokenProtected = null;
            org.GoogleAccountEmail = null;
            if (forgetClient)
                org.GoogleClientSecretsProtected = null;
        }, ct);

    public async Task<IReadOnlyList<string>> GetKeywordsAsync(Guid organizationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var stored = await db.Organizations.Where(o => o.Id == organizationId).Select(o => o.GmailKeywords).FirstOrDefaultAsync(ct);
        return stored is null ? DefaultKeywords : ParseKeywords(stored);
    }

    public Task SaveKeywordsAsync(Guid organizationId, IEnumerable<string> keywords, CancellationToken ct = default) =>
        UpdateAsync(organizationId, org => org.GmailKeywords = string.Join('\n', ParseKeywords(string.Join('\n', keywords))), ct);

    public static IReadOnlyList<string> ParseKeywords(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(k => k.Length <= 100)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(30)
            .ToList();

    // ── OAuth ────────────────────────────────────────────────────────────────

    /// <summary>Aadress, kuhu brauser suunatakse Google'i sisselogimiseks.</summary>
    public async Task<string> CreateAuthorizationUrlAsync(Guid organizationId, string redirectUri, string state, CancellationToken ct = default)
    {
        var flow = await CreateFlowAsync(organizationId, ct)
            ?? throw new InvalidOperationException("Google'i OAuth clienti JSON on lisamata.");

        var request = (GoogleAuthorizationCodeRequestUrl)flow.CreateAuthorizationCodeRequest(redirectUri);
        request.State = state;
        request.AccessType = "offline";  // refresh token – ei pea iga kord uuesti sisse logima
        request.Prompt = "consent";
        return request.Build().AbsoluteUri;
    }

    /// <summary>Google suunas tagasi koodiga → vaheta tokeni vastu (salvestub OrganizationTokenStore'i kaudu).</summary>
    public async Task<string> CompleteAsync(Guid organizationId, string code, string redirectUri, CancellationToken ct = default)
    {
        var flow = await CreateFlowAsync(organizationId, ct)
            ?? throw new InvalidOperationException("Google'i OAuth clienti JSON on lisamata.");

        var token = await flow.ExchangeCodeForTokenAsync(organizationId.ToString(), code, redirectUri, ct);
        var gmail = GmailClient.FromCredential(new UserCredential(flow, organizationId.ToString(), token));
        var email = await gmail.GetEmailAddressAsync(ct);

        await UpdateAsync(organizationId, org => org.GoogleAccountEmail = email, ct);
        return email;
    }

    /// <summary>Kas olemasolev ühendus lubab mustandeid? (Varem ühendatud ainult lugemisõigusega.)</summary>
    public async Task<bool> CanCreateDraftsAsync(Guid organizationId, CancellationToken ct = default)
    {
        var flow = await CreateFlowAsync(organizationId, ct);
        var token = flow is null ? null : await flow.LoadTokenAsync(organizationId.ToString(), ct);
        return token?.Scope?.Contains("gmail.compose", StringComparison.Ordinal) == true;
    }

    /// <summary>Gmaili klient või null, kui ühendus puudub.</summary>
    public async Task<GmailClient?> GetClientAsync(Guid organizationId, CancellationToken ct = default)
    {
        var flow = await CreateFlowAsync(organizationId, ct);
        if (flow is null)
            return null;

        var token = await flow.LoadTokenAsync(organizationId.ToString(), ct);
        return token is null ? null : GmailClient.FromCredential(new UserCredential(flow, organizationId.ToString(), token));
    }

    async Task<GoogleAuthorizationCodeFlow?> CreateFlowAsync(Guid organizationId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var protectedJson = await db.Organizations.Where(o => o.Id == organizationId)
            .Select(o => o.GoogleClientSecretsProtected).FirstOrDefaultAsync(ct);
        if (protectedJson is null)
            return null;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(_protector.Unprotect(protectedJson)));
        var secrets = (await GoogleClientSecrets.FromStreamAsync(stream, ct)).Secrets;

        return new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = secrets,
            Scopes = Scopes,
            DataStore = new OrganizationTokenStore(dbFactory, _protector, organizationId),
        });
    }

    async Task UpdateAsync(Guid organizationId, Action<Organization> change, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        change(org);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Google'i teegi tokenihoidla: üks token ettevõtte kohta, krüpteeritult Organizations tabelis.
/// Teek kutsub StoreAsync ka siis, kui token automaatselt uueneb.
/// </summary>
public sealed class OrganizationTokenStore(IDbContextFactory<AppDbContext> dbFactory, IDataProtector protector, Guid organizationId) : IDataStore
{
    public async Task StoreAsync<T>(string key, T value)
    {
        var json = NewtonsoftJsonSerializer.Instance.Serialize(value);
        await SetAsync(protector.Protect(json));
    }

    public Task DeleteAsync<T>(string key) => SetAsync(null);

    public async Task<T> GetAsync<T>(string key)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var stored = await db.Organizations.Where(o => o.Id == organizationId).Select(o => o.GoogleTokenProtected).FirstOrDefaultAsync();
        return stored is null ? default! : NewtonsoftJsonSerializer.Instance.Deserialize<T>(protector.Unprotect(stored));
    }

    public Task ClearAsync() => SetAsync(null);

    async Task SetAsync(string? value)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId);
        org.GoogleTokenProtected = value;
        await db.SaveChangesAsync();
    }
}
