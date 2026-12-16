using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace InvoiceApp.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<ExchangeRateEntry> ExchangeRates => Set<ExchangeRateEntry>();
    public DbSet<BankTransaction> BankTransactions => Set<BankTransaction>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<PayrollEntry> Payroll => Set<PayrollEntry>();
    public DbSet<Trip> Trips => Set<Trip>();
    public DbSet<SupplierCost> SupplierCosts => Set<SupplierCost>();

    /// <summary>
    /// SQLite ei oska DateTimeOffset'i järgi sorteerida ega võrrelda. Salvestame selle arvuna
    /// (UTC ticks + nihe) – siis töötab ORDER BY ja WHERE andmebaasis.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
        builder.Properties<DateTimeOffset?>().HaveConversion<DateTimeOffsetToBinaryConverter>();
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Organization>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.RegCode).HasMaxLength(20);
            e.Property(x => x.VatNumber).HasMaxLength(20);
            e.Property(x => x.AnthropicApiKeyProtected).HasMaxLength(2000);
            e.Property(x => x.AnthropicApiKeyHint).HasMaxLength(10);
            e.Property(x => x.AiProvider).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.AiModel).HasMaxLength(100);
            e.Property(x => x.AiBaseUrl).HasMaxLength(500);
            e.Property(x => x.OpenAiApiKeyProtected).HasMaxLength(2000);
            e.Property(x => x.OpenAiApiKeyHint).HasMaxLength(10);
            e.Property(x => x.GoogleClientSecretsProtected).HasMaxLength(4000);
            e.Property(x => x.GoogleTokenProtected).HasMaxLength(4000);
            e.Property(x => x.GoogleAccountEmail).HasMaxLength(320);
            e.Property(x => x.GmailKeywords).HasMaxLength(2000);
            e.Property(x => x.AccountantEmail).HasMaxLength(320);
            e.Property(x => x.MicrosoftClientId).HasMaxLength(64);
            e.Property(x => x.MicrosoftTokenProtected).HasMaxLength(8000);
            e.Property(x => x.MicrosoftAccountEmail).HasMaxLength(320);
            e.Property(x => x.TaxReferenceNumber).HasMaxLength(30);
            e.Property(x => x.EArveldajaKeyProtected).HasMaxLength(2000);
            e.Property(x => x.EArveldajaConnectedAs).HasMaxLength(100);
            e.Property(x => x.EArveldajaKindAccountsJson).HasMaxLength(2000);
        });

        builder.Entity<BankTransaction>(e =>
        {
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.OrganizationId, x.AccountIban, x.BankRef }).IsUnique();
            e.HasIndex(x => new { x.OrganizationId, x.BookingDate });
            e.Property(x => x.AccountIban).HasMaxLength(34);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.CounterpartyName).HasMaxLength(300);
            e.Property(x => x.CounterpartyIban).HasMaxLength(34);
            e.Property(x => x.Reference).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.BankRef).HasMaxLength(100);
            e.Property(x => x.BankCode).HasMaxLength(50);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.ForPeriod).HasMaxLength(7);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.EArveldajaError).HasMaxLength(500);
            e.Property(x => x.SuggestedBy).HasMaxLength(10);
            e.Property(x => x.Flag).HasMaxLength(300);
        });

        builder.Entity<SupplierCost>(e =>
        {
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.OrganizationId, x.SupplierKey }).IsUnique();
            e.Property(x => x.SupplierKey).HasMaxLength(200);
            e.Property(x => x.SupplierName).HasMaxLength(200);
        });

        builder.Entity<Person>(e =>
        {
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.OrganizationId);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.PersonalCodeProtected).HasMaxLength(1000);
            e.Property(x => x.PersonalCodeHint).HasMaxLength(10);
            e.Property(x => x.Iban).HasMaxLength(34);
            e.Property(x => x.Contract).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.MonthlyGross).HasPrecision(18, 2);
            e.Property(x => x.PensionRate).HasPrecision(5, 4);
            e.Property(x => x.TaxFreeIncome).HasPrecision(18, 2);
        });

        builder.Entity<PayrollEntry>(e =>
        {
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.OrganizationId, x.PaidPeriod });
            e.HasIndex(x => new { x.PersonId, x.PaidPeriod, x.WorkPeriod }).IsUnique();
            e.Property(x => x.PaidPeriod).HasMaxLength(7);
            e.Property(x => x.WorkPeriod).HasMaxLength(7);
            e.Property(x => x.Gross).HasPrecision(18, 2);
            e.Property(x => x.Note).HasMaxLength(500);
        });

        builder.Entity<Trip>(e =>
        {
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.OrganizationId, x.Date });
            e.Property(x => x.Route).HasMaxLength(300);
            e.Property(x => x.Purpose).HasMaxLength(300);
            e.Property(x => x.Kilometres).HasPrecision(10, 1);
        });

        builder.Entity<ExchangeRateEntry>(e =>
        {
            e.HasKey(x => new { x.Currency, x.Date });
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.Rate).HasPrecision(18, 6);
        });

        builder.Entity<AppUser>()
            .HasOne(u => u.Organization)
            .WithMany()
            .HasForeignKey(u => u.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<Document>(e =>
        {
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.EArveldajaError).HasMaxLength(500);

            // Sama fail ühe organisatsiooni sees ainult üks kord (duplikaatide kaitse andmebaasi tasemel).
            e.HasIndex(x => new { x.OrganizationId, x.Sha256 }).IsUnique();
            // Kuu vaade: organisatsioon + kuupäev.
            e.HasIndex(x => new { x.OrganizationId, x.AccountingDate });

            e.Property(x => x.FileName).HasMaxLength(300);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.StoragePath).HasMaxLength(500);
            e.Property(x => x.GmailMessageId).HasMaxLength(100);
            e.Property(x => x.Model).HasMaxLength(100);
            e.Property(x => x.StatusReason).HasMaxLength(1000);
            e.Property(x => x.EurRate).HasPrecision(18, 6);

            // Enumid tekstina – andmebaasis loetav ja ei lähe katki, kui enumi järjekord muutub.
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);

            e.OwnsOne(x => x.Data, d =>
            {
                d.Property(x => x.DocumentType).HasConversion<string>().HasMaxLength(30);
                d.Property(x => x.SupplierName).HasMaxLength(300);
                d.Property(x => x.SupplierRegCode).HasMaxLength(30);
                d.Property(x => x.SupplierCountry).HasMaxLength(2);
                d.Property(x => x.SupplierVatNumber).HasMaxLength(30);
                d.Property(x => x.BuyerName).HasMaxLength(300);
                d.Property(x => x.BuyerRegCode).HasMaxLength(30);
                d.Property(x => x.InvoiceNumber).HasMaxLength(100);
                d.Property(x => x.Currency).HasMaxLength(3);
                d.Property(x => x.NetAmount).HasPrecision(18, 2);
                d.Property(x => x.VatAmount).HasPrecision(18, 2);
                d.Property(x => x.TotalAmount).HasPrecision(18, 2);
                d.Property(x => x.Notes).HasMaxLength(2000);
            });
            e.Navigation(x => x.Data).IsRequired();

            e.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("DocumentLines");
                l.WithOwner().HasForeignKey("DocumentId");
                l.Property<int>("Id");
                l.HasKey("Id");
                l.Property(x => x.Description).HasMaxLength(200);
                l.Property(x => x.Net).HasPrecision(18, 2);
                l.Property(x => x.Vat).HasPrecision(18, 2);
                l.Property(x => x.VatRate).HasPrecision(5, 2);
            });
        });
    }
}
