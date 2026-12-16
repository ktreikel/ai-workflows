using System.Diagnostics;
using InvoiceApp.Components;
using InvoiceApp.Data;
using InvoiceApp.Endpoints;
using InvoiceApp.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

// Allalaaditud programmis on wwwroot exe kõrval – siis on see sisujuur, sõltumata sellest,
// kust programm käivitati (topeltklõps, otsetee, terminal). Arenduses (dotnet run) vaikimisi projekti kaust.
var publishedRoot = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot")) ? AppContext.BaseDirectory : null;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = publishedRoot });

// ── Andmed kasutaja arvutis ─────────────────────────────────────────────────
// Windows: %LOCALAPPDATA%\Arved   macOS: ~/Library/Application Support/Arved   Linux: ~/.local/share/Arved
// Seal on andmebaas (arved.db), PDF-id (files) ja krüpteerimisvõtmed (keys). Varunda seda kausta.
var dataDir = builder.Configuration["Arved:DataDirectory"]
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Arved");
Directory.CreateDirectory(dataDir);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? $"Data Source={Path.Combine(dataDir, "arved.db")}";

// Tehas Blazori komponentidele ja taustatööle, scoped DbContext Identity jaoks.
builder.Services.AddDbContextFactory<AppDbContext>(o => o.UseSqlite(connectionString));
builder.Services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext());

// Krüpteerimisvõtmed (sisselogimise küpsis, API võti) püsivad üle taaskäivituste.
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("Arved")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));
if (OperatingSystem.IsWindows())
    dataProtection.ProtectKeysWithDpapi(); // võtmefailid on Windowsi kasutajakontoga seotud

// ── Kasutajad ja sisselogimine ──────────────────────────────────────────────
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/login";
    o.ExpireTimeSpan = TimeSpan.FromDays(30);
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
builder.Services.AddSingleton<IFileStore>(new LocalFileStore(builder.Configuration["Storage:Root"] ?? Path.Combine(dataDir, "files")));
builder.Services.AddSingleton<ExtractionQueue>();
builder.Services.AddSingleton<DocumentService>();
builder.Services.AddSingleton<DocumentProcessor>();
builder.Services.AddSingleton<OrganizationSettings>();
builder.Services.AddHttpClient(ExtractorFactory.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(3));
builder.Services.AddSingleton<IExtractorFactory, ExtractorFactory>();
builder.Services.AddHttpClient(ExchangeRateService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton<IExchangeRates, ExchangeRateService>();
builder.Services.AddSingleton<GoogleConnection>();
builder.Services.AddHttpClient(MicrosoftConnection.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(2));
builder.Services.AddSingleton<MicrosoftConnection>();
builder.Services.AddSingleton<MonthMail>();
builder.Services.AddSingleton<BankService>();
builder.Services.AddSingleton<IStructuredAiFactory, StructuredAiFactory>();
builder.Services.AddSingleton<PayrollService>();
builder.Services.AddHttpClient(EArveldajaService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddSingleton<EArveldajaService>();
builder.Services.AddHostedService<ExtractionWorker>();

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();

// Andmebaas luuakse/uuendatakse käivitamisel – kasutaja ei pea midagi tegema.
await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();

if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/error", createScopeForErrors: true);

// HTTPS-i pole vaja: programm kuulab ainult sinu arvutis (127.0.0.1), mitte võrgus.
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapAccountEndpoints();
app.MapFileEndpoints();
app.MapGoogleEndpoints();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

if (app.Configuration.GetValue("Arved:OpenBrowser", false))
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();
        if (url is null)
            return;
        Console.WriteLine();
        Console.WriteLine($"  Arved töötab: {url}");
        Console.WriteLine($"  Andmed:       {dataDir}");
        Console.WriteLine("  Peatamiseks sulge see aken.");
        Console.WriteLine();
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { /* ava aadress käsitsi */ }
    });
}

app.Run();

public partial class Program;
