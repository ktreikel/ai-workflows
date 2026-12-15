using System.Security.Claims;
using System.Security.Cryptography;
using InvoiceApp.Data;
using InvoiceApp.Services;
using Microsoft.AspNetCore.Identity;

namespace InvoiceApp.Endpoints;

public static class AccountEndpoints
{
    public static void MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/logout", async (SignInManager<AppUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.LocalRedirect("~/login");
        }).RequireAuthorization();
    }
}

/// <summary>
/// Failid brauserile (PDF eelvaade, CSV). Organisatsioon tuleb ALATI sisselogimise küpsisest,
/// mitte URL-ist – võõra dokumendi id-ga saab vastuseks 404.
/// </summary>
/// <summary>
/// Gmaili ühendamine (OAuth). „state“ on juhuslik väärtus küpsises: kaitseb selle eest, et keegi teine
/// suunab sinu brauseri oma Google'i koodiga tagasi (CSRF).
/// </summary>
public static class GoogleEndpoints
{
    const string StateCookie = "arved_google_state";

    public static void MapGoogleEndpoints(this IEndpointRouteBuilder app)
    {
        var google = app.MapGroup("/google").RequireAuthorization();

        google.MapGet("/connect", async (HttpContext http, ClaimsPrincipal user, GoogleConnection connection, CancellationToken ct) =>
        {
            var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            http.Response.Cookies.Append(StateCookie, state, new CookieOptions
            {
                HttpOnly = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromMinutes(10), Path = "/google",
            });
            try
            {
                return Results.Redirect(await connection.CreateAuthorizationUrlAsync(user.OrganizationId(), RedirectUri(http), state, ct));
            }
            catch (InvalidOperationException ex)
            {
                return Results.LocalRedirect($"~/import?viga={Uri.EscapeDataString(ex.Message)}");
            }
        });

        google.MapGet("/callback", async (HttpContext http, ClaimsPrincipal user, GoogleConnection connection,
            string? code, string? state, string? error, CancellationToken ct) =>
        {
            var expected = http.Request.Cookies[StateCookie];
            http.Response.Cookies.Delete(StateCookie, new CookieOptions { Path = "/google" });

            if (error is not null)
                return Results.LocalRedirect($"~/import?viga={Uri.EscapeDataString("Google: " + error)}");
            if (code is null || state is null || expected is null || !CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(state), System.Text.Encoding.ASCII.GetBytes(expected)))
                return Results.LocalRedirect($"~/import?viga={Uri.EscapeDataString("Ühendus aegus või oli vigane – proovi uuesti.")}");

            try
            {
                await connection.CompleteAsync(user.OrganizationId(), code, RedirectUri(http), ct);
                return Results.LocalRedirect("~/import");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Results.LocalRedirect($"~/import?viga={Uri.EscapeDataString("Gmaili ühendamine ebaõnnestus: " + ex.Message)}");
            }
        });
    }

    /// <summary>Desktop OAuth client lubab loopback-aadressi (http://127.0.0.1:port/…) – just see meil ongi.</summary>
    static string RedirectUri(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}/google/callback";
}

public static class FileEndpoints
{
    public static void MapFileEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        api.MapGet("/documents/{id:guid}/pdf", async (Guid id, ClaimsPrincipal user, DocumentService docs, CancellationToken ct) =>
        {
            var doc = await docs.GetAsync(user.OrganizationId(), id, ct);
            var bytes = doc is null ? null : await docs.ReadPdfAsync(user.OrganizationId(), id, ct);
            return bytes is null ? Results.NotFound() : Results.File(bytes, DocumentService.ContentType(doc!));
        });

        api.MapGet("/months/{key}/csv", async (string key, ClaimsPrincipal user, DocumentService docs, CancellationToken ct) =>
        {
            Period period;
            try { period = Period.Parse(key); }
            catch (FormatException) { return Results.BadRequest(); }

            var report = MonthReport.Build(period, await docs.ListAsync(user.OrganizationId(), period, ct));
            return Results.File(report.ToCsv(), "text/csv; charset=utf-8", $"kaibemaks-{period.Key}.csv");
        });

        // Kiri raamatupidajale .eml-failina – Outlook / Windowsi Mail avab selle mustandina.
        api.MapGet("/months/{key}/email.eml", async (string key, ClaimsPrincipal user, OrganizationSettings settings, MonthMail mail, CancellationToken ct) =>
        {
            Period period;
            try { period = Period.Parse(key); }
            catch (FormatException) { return Results.BadRequest(); }

            var org = await settings.GetAsync(user.OrganizationId(), ct);
            if (org?.AccountantEmail is not { } to)
                return Results.BadRequest("Raamatupidaja e-post on seadistamata.");
            var message = await mail.BuildAsync(user.OrganizationId(), period, to, ct: ct);
            return message is null
                ? Results.NotFound()
                : Results.File(MonthMail.ToEml(message), "message/rfc822", $"arved-{period.Key}.eml");
        });
    }
}
