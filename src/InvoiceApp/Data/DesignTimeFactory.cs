using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace InvoiceApp.Data;

/// <summary>
/// Ainult „dotnet ef migrations add“ jaoks: annab DbContexti ilma rakendust käivitamata.
/// Migratsioonid on andmebaasi muudatuste ajalugu koodina (Data/Migrations) – rakendus rakendab need käivitamisel ise.
/// </summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=design-time.db").Options);
}
