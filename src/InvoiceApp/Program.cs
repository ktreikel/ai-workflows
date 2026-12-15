using Anthropic;
using InvoiceApp.Components;
using InvoiceApp.Data;
using InvoiceApp.Endpoints;
using InvoiceApp.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// ── Andmebaas ────────────────────────────────────────────────────────────────
// Ühendus: appsettings.Development.json (kohalik docker compose) või keskkonnamuutuja
// ConnectionStrings__Default tootmises. Paroole repos ei hoita.
var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default puudub.");

// Tehas Blazori komponentidele ja taustatööle, scoped DbContext Identity jaoks.
builder.Services.AddDbContextFactory<AppDbContext>(o => o.UseNpgsql(connectionString));
builder.Services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext());

// ── Kasutajad ja sisselogimine ──────────────────────────────────────────────
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/login";
    o.ExpireTimeSpan = TimeSpan.FromDays(14);
    o.SlidingExpiration = true;
});
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();

builder.Services.AddIdentityCore<AppUser>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Password.RequiredLength = 10;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.MaxFailedAccessAttempts = 5;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager()
    .AddClaimsPrincipalFactory<AppClaimsFactory>()
    .AddDefaultTokenProviders();

// ── Rakenduse teenused ──────────────────────────────────────────────────────
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IFileStore>(new LocalFileStore(
    builder.Configuration["Storage:Root"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "files")));
builder.Services.AddSingleton<ExtractionQueue>();
builder.Services.AddSingleton<DocumentService>();
builder.Services.AddSingleton<DocumentProcessor>();
builder.Services.AddHostedService<ExtractionWorker>();

// Claude: võti keskkonnamuutujast ANTHROPIC_API_KEY (SaaS-is maksab platvorm, kulu salvestatakse dokumendi juurde).
builder.Services.AddSingleton<IInvoiceExtractor>(_ =>
    new ClaudeInvoiceExtractor(new AnthropicClient(), new ExtractorOptions()));

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    // Arenduses rakendatakse migratsioonid käivitamisel. Tootmises eraldi sammuna (docs/04).
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (!db.Database.GetMigrations().Any())
        throw new InvalidOperationException(
            "Andmebaasi migratsioone pole. Käivita repo juurest: dotnet ef migrations add Algus --project src/InvoiceApp (vt docs/04).");
    await db.Database.MigrateAsync();
}
else
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapAccountEndpoints();
app.MapFileEndpoints();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();

public partial class Program;
