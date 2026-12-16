using System.Globalization;
using InvoiceApp.Data;
using InvoiceCollector.Bank;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Services;

public sealed record PersonInput(
    Guid? Id,
    string Name,
    string? Iban,
    bool IsOwner,
    ContractType Contract,
    bool SocialTaxMinimum);

/// <summary>Töötajad ja omanikud – pangaridade sidumiseks inimesega.</summary>
public sealed class PeopleService(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<IReadOnlyList<Person>> PeopleAsync(Guid organizationId, bool includeInactive = false, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.People.AsNoTracking()
            .Where(p => p.OrganizationId == organizationId && (includeInactive || p.Active))
            .OrderByDescending(p => p.IsOwner).ThenBy(p => p.Name)
            .ToListAsync(ct);
    }

    public async Task<Guid> SavePersonAsync(Guid organizationId, PersonInput input, CancellationToken ct = default)
    {
        var name = input.Name?.Trim();
        if (string.IsNullOrEmpty(name))
            throw new InvalidOperationException("Sisesta nimi.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var person = input.Id is { } id
            ? await db.People.FirstOrDefaultAsync(p => p.OrganizationId == organizationId && p.Id == id, ct)
              ?? throw new InvalidOperationException("Inimest ei leitud.")
            : db.People.Add(new Person { OrganizationId = organizationId, Name = name }).Entity;

        person.Name = name;
        person.Iban = Camt053Reader.Normalize(input.Iban);
        person.IsOwner = input.IsOwner;
        person.Contract = input.Contract;
        person.SocialTaxMinimum = input.Contract == ContractType.Employment && input.SocialTaxMinimum;
        person.Active = true;
        await db.SaveChangesAsync(ct);
        return person.Id;
    }

    public async Task DeactivatePersonAsync(Guid organizationId, Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var person = await db.People.FirstOrDefaultAsync(p => p.OrganizationId == organizationId && p.Id == id, ct);
        if (person is null)
            return;
        person.Active = false;
        await db.SaveChangesAsync(ct);
    }

    public static string Money(decimal value) => value.ToString("N2", CultureInfo.GetCultureInfo("et-EE"));
}
