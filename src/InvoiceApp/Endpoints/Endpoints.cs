using System.Security.Claims;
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
public static class FileEndpoints
{
    public static void MapFileEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        api.MapGet("/documents/{id:guid}/pdf", async (Guid id, ClaimsPrincipal user, DocumentService docs, CancellationToken ct) =>
        {
            var bytes = await docs.ReadPdfAsync(user.OrganizationId(), id, ct);
            return bytes is null ? Results.NotFound() : Results.File(bytes, "application/pdf");
        });

        api.MapGet("/months/{key}/csv", async (string key, ClaimsPrincipal user, DocumentService docs, CancellationToken ct) =>
        {
            Period period;
            try { period = Period.Parse(key); }
            catch (FormatException) { return Results.BadRequest(); }

            var report = MonthReport.Build(period, await docs.ListAsync(user.OrganizationId(), period, ct));
            return Results.File(report.ToCsv(), "text/csv; charset=utf-8", $"kaibemaks-{period.Key}.csv");
        });
    }
}
