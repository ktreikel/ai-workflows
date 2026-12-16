using System.Text.Json.Nodes;
using InvoiceApp.Data;
using InvoiceCollector.Outlook;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Services;

public sealed record DeviceCode(string UserCode, string VerificationUri, string Code, int IntervalSeconds, DateTimeOffset ExpiresAt);

/// <summary>
/// Outlooki ühendus „device code“ vooga: programm näitab koodi, kasutaja avab microsoft.com/devicelogin,
/// sisestab koodi ja logib sisse. Ei vaja tagasisuunamise aadressi ega saladust – sobib kohalikule programmile.
///
/// Rakenduse ID (client ID): kasutaja enda Entra ID registreeringust või seadete failist (Microsoft:ClientId).
/// Token (refresh token) krüpteeritult andmebaasis, nagu Gmailil.
/// </summary>
public sealed class MicrosoftConnection(
    IDbContextFactory<AppDbContext> dbFactory, IDataProtectionProvider protection, IHttpClientFactory httpClients, IConfiguration config, TimeProvider clock)
{
    public const string HttpClientName = "microsoft";
    public const string Scopes = "offline_access User.Read Mail.Read";   // ainult lugemine
    const string Authority = "https://login.microsoftonline.com/common/oauth2/v2.0";

    readonly IDataProtector _protector = protection.CreateProtector("Arved.Microsoft.v1");

    public string? DefaultClientId => config["Microsoft:ClientId"];

    public async Task<string?> GetClientIdAsync(Guid organizationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var own = await db.Organizations.Where(o => o.Id == organizationId).Select(o => o.MicrosoftClientId).FirstOrDefaultAsync(ct);
        return own ?? DefaultClientId;
    }

    public Task SaveClientIdAsync(Guid organizationId, string? clientId, CancellationToken ct = default)
    {
        var id = clientId?.Trim();
        if (!string.IsNullOrEmpty(id) && !Guid.TryParse(id, out _))
            throw new InvalidOperationException("Rakenduse ID (Application (client) ID) on kujul 00000000-0000-0000-0000-000000000000.");
        return UpdateAsync(organizationId, org =>
        {
            org.MicrosoftClientId = string.IsNullOrEmpty(id) ? null : id;
            org.MicrosoftTokenProtected = null;
            org.MicrosoftAccountEmail = null;
        }, ct);
    }

    public Task DisconnectAsync(Guid organizationId, CancellationToken ct = default) =>
        UpdateAsync(organizationId, org => { org.MicrosoftTokenProtected = null; org.MicrosoftAccountEmail = null; }, ct);

    // ── Device code voog ─────────────────────────────────────────────────────

    public async Task<DeviceCode> StartAsync(Guid organizationId, CancellationToken ct = default)
    {
        var clientId = await GetClientIdAsync(organizationId, ct) ?? throw new InvalidOperationException("Rakenduse ID puudub.");
        var json = await PostFormAsync($"{Authority}/devicecode", new() { ["client_id"] = clientId, ["scope"] = Scopes }, ct);
        return new DeviceCode(
            json["user_code"]!.GetValue<string>(),
            json["verification_uri"]!.GetValue<string>(),
            json["device_code"]!.GetValue<string>(),
            json["interval"]?.GetValue<int>() ?? 5,
            clock.GetUtcNow().AddSeconds(json["expires_in"]?.GetValue<int>() ?? 900));
    }

    /// <summary>true = ühendatud; false = kasutaja pole veel koodi sisestanud (proovi hiljem); viga = katkesta.</summary>
    public async Task<bool> PollAsync(Guid organizationId, DeviceCode code, CancellationToken ct = default)
    {
        var clientId = await GetClientIdAsync(organizationId, ct) ?? throw new InvalidOperationException("Rakenduse ID puudub.");
        var json = await PostFormAsync($"{Authority}/token", new()
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["client_id"] = clientId,
            ["device_code"] = code.Code,
        }, ct, allowError: true);

        switch (json["error"]?.GetValue<string>())
        {
            case null:
                await StoreTokenAsync(organizationId, json, ct);
                var email = await (await GetClientAsync(organizationId, ct))!.GetEmailAddressAsync(ct);
                await UpdateAsync(organizationId, org => org.MicrosoftAccountEmail = email, ct);
                return true;
            case "authorization_pending" or "slow_down":
                return false;
            case "expired_token" or "code_expired":
                throw new InvalidOperationException("Kood aegus – alusta uuesti.");
            case "authorization_declined" or "access_denied":
                throw new InvalidOperationException("Sisselogimine katkestati.");
            default:
                throw new InvalidOperationException(json["error_description"]?.GetValue<string>() ?? "Microsoft keeldus.");
        }
    }

    public async Task<OutlookClient?> GetClientAsync(Guid organizationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var hasToken = await db.Organizations.AnyAsync(o => o.Id == organizationId && o.MicrosoftTokenProtected != null, ct);
        return hasToken
            ? new OutlookClient(httpClients.CreateClient(HttpClientName), token => GetAccessTokenAsync(organizationId, token))
            : null;
    }

    /// <summary>Kehtiv ligipääsutoken; aegumise lähedal uuendatakse refresh tokeniga.</summary>
    async Task<string> GetAccessTokenAsync(Guid organizationId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == organizationId, ct);
        var stored = JsonNode.Parse(_protector.Unprotect(org.MicrosoftTokenProtected ?? throw new InvalidOperationException("Outlook pole ühendatud.")))!;

        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(stored["expires_at"]!.GetValue<long>());
        if (expiresAt > clock.GetUtcNow().AddMinutes(2))
            return stored["access_token"]!.GetValue<string>();

        var clientId = org.MicrosoftClientId ?? DefaultClientId ?? throw new InvalidOperationException("Rakenduse ID puudub.");
        var json = await PostFormAsync($"{Authority}/token", new()
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["refresh_token"] = stored["refresh_token"]!.GetValue<string>(),
            ["scope"] = Scopes,
        }, ct, allowError: true);
        if (json["error"] is not null)
            throw new InvalidOperationException("Outlooki ühendus on aegunud – katkesta ühendus ja ühenda uuesti.");

        await StoreTokenAsync(organizationId, json, ct, fallbackRefresh: stored["refresh_token"]!.GetValue<string>());
        return json["access_token"]!.GetValue<string>();
    }

    async Task StoreTokenAsync(Guid organizationId, JsonNode response, CancellationToken ct, string? fallbackRefresh = null)
    {
        var token = new JsonObject
        {
            ["access_token"] = response["access_token"]!.GetValue<string>(),
            ["refresh_token"] = response["refresh_token"]?.GetValue<string>() ?? fallbackRefresh,
            ["expires_at"] = clock.GetUtcNow().AddSeconds(response["expires_in"]?.GetValue<int>() ?? 3600).ToUnixTimeSeconds(),
        };
        await UpdateAsync(organizationId, org => org.MicrosoftTokenProtected = _protector.Protect(token.ToJsonString()), ct);
    }

    async Task<JsonNode> PostFormAsync(string url, Dictionary<string, string> form, CancellationToken ct, bool allowError = false)
    {
        using var response = await httpClients.CreateClient(HttpClientName).PostAsync(url, new FormUrlEncodedContent(form), ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        var json = JsonNode.Parse(body) ?? new JsonObject();
        if (!response.IsSuccessStatusCode && !allowError)
            throw new InvalidOperationException(json["error_description"]?.GetValue<string>() ?? $"Microsoft vastas veaga {(int)response.StatusCode}.");
        return json;
    }

    async Task UpdateAsync(Guid organizationId, Action<Organization> change, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        change(org);
        await db.SaveChangesAsync(ct);
    }
}
