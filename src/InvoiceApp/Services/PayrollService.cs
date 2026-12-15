using System.Globalization;
using InvoiceApp.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Services;

public sealed record PersonInput(
    Guid? Id,
    string Name,
    string? PersonalCode,
    string? Iban,
    bool IsOwner,
    ContractType Contract,
    decimal? MonthlyGross,
    decimal PensionRate,
    decimal TaxFreeIncome,
    bool SocialTaxMinimum);

/// <summary>Töötajad, palgad, sõidupäevik ja kuu TSD kokkupanek.</summary>
public sealed class PayrollService(IDbContextFactory<AppDbContext> dbFactory, IDataProtectionProvider protection, BankService bank)
{
    readonly IDataProtector _protector = protection.CreateProtector("Arved.PersonalCode.v1");

    // ── Inimesed ──────────────────────────────────────────────────────────────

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
        if (input.PensionRate is not (0m or 0.02m or 0.04m or 0.06m))
            throw new InvalidOperationException("II samba määr saab olla 0%, 2%, 4% või 6%.");
        if (input.TaxFreeIncome < 0 || input.TaxFreeIncome > 700)
            throw new InvalidOperationException("Maksuvaba tulu saab olla 0–700 € kuus.");
        if (input.MonthlyGross is < 0)
            throw new InvalidOperationException("Brutopalk ei saa olla negatiivne.");
        var code = input.PersonalCode?.Trim();
        if (!string.IsNullOrEmpty(code) && !IsValidPersonalCode(code))
            throw new InvalidOperationException("Isikukood ei ole korrektne (11 numbrit, kontrollnumber peab klappima).");
        var iban = Camt053Reader_Normalize(input.Iban);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var person = input.Id is { } id
            ? await db.People.FirstOrDefaultAsync(p => p.OrganizationId == organizationId && p.Id == id, ct)
              ?? throw new InvalidOperationException("Inimest ei leitud.")
            : db.People.Add(new Person { OrganizationId = organizationId, Name = name }).Entity;

        person.Name = name;
        person.Iban = iban;
        person.IsOwner = input.IsOwner;
        person.Contract = input.Contract;
        person.MonthlyGross = input.MonthlyGross;
        person.PensionRate = input.PensionRate;
        person.TaxFreeIncome = input.TaxFreeIncome;
        person.SocialTaxMinimum = input.Contract == ContractType.Employment && input.SocialTaxMinimum;
        person.Active = true;
        // Tühi väli = jäta isikukood samaks (seda ei näidata vormis tagasi).
        if (!string.IsNullOrEmpty(code))
        {
            person.PersonalCodeProtected = _protector.Protect(code);
            person.PersonalCodeHint = "…" + code[^4..];
        }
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

    /// <summary>Isikukood lahtiselt – ainult e-MTA-sse sisestamiseks näitamiseks.</summary>
    public string? PersonalCode(Person person) =>
        person.PersonalCodeProtected is { } p ? _protector.Unprotect(p) : null;

    /// <summary>Eesti isikukoodi kontrollnumber (1. ja 2. astme kaalud).</summary>
    public static bool IsValidPersonalCode(string code)
    {
        if (code.Length != 11 || !code.All(char.IsAsciiDigit))
            return false;
        int[] w1 = [1, 2, 3, 4, 5, 6, 7, 8, 9, 1], w2 = [3, 4, 5, 6, 7, 8, 9, 1, 2, 3];
        int Sum(int[] w) => Enumerable.Range(0, 10).Sum(i => (code[i] - '0') * w[i]);
        var check = Sum(w1) % 11;
        if (check == 10)
            check = Sum(w2) % 11 % 10;
        return check == code[10] - '0';
    }

    static string? Camt053Reader_Normalize(string? iban) => Camt053Reader.Normalize(iban);

    // ── Palgad ────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<PayrollEntry>> PayrollAsync(Guid organizationId, Period paidIn, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Payroll.AsNoTracking()
            .Where(e => e.OrganizationId == organizationId && e.PaidPeriod == paidIn.Key)
            .ToListAsync(ct);
    }

    /// <summary>Lisa või muuda palgarida. gross = null kustutab rea.</summary>
    public async Task SetPayrollAsync(Guid organizationId, Guid personId, Period paidIn, Period workedIn, decimal? gross, CancellationToken ct = default)
    {
        if (gross is < 0)
            throw new InvalidOperationException("Brutopalk ei saa olla negatiivne.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.People.AnyAsync(p => p.OrganizationId == organizationId && p.Id == personId, ct))
            throw new InvalidOperationException("Inimest ei leitud.");

        var entry = await db.Payroll.FirstOrDefaultAsync(e => e.OrganizationId == organizationId && e.PersonId == personId
                                                               && e.PaidPeriod == paidIn.Key && e.WorkPeriod == workedIn.Key, ct);
        if (gross is null)
        {
            if (entry is not null)
                db.Payroll.Remove(entry);
        }
        else if (entry is null)
        {
            db.Payroll.Add(new PayrollEntry { OrganizationId = organizationId, PersonId = personId, PaidPeriod = paidIn.Key, WorkPeriod = workedIn.Key, Gross = gross.Value });
        }
        else
        {
            entry.Gross = gross.Value;
        }
        await db.SaveChangesAsync(ct);
    }

    // ── Sõidupäevik ───────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<Trip>> TripsAsync(Guid organizationId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Trips.AsNoTracking()
            .Where(t => t.OrganizationId == organizationId && t.Date >= from && t.Date <= to)
            .OrderBy(t => t.Date)
            .ToListAsync(ct);
    }

    public async Task AddTripAsync(Guid organizationId, Guid personId, DateOnly date, string route, string purpose, decimal km, int? odometerStart, int? odometerEnd, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(route) || string.IsNullOrWhiteSpace(purpose))
            throw new InvalidOperationException("Sõidupäevikus peavad olema marsruut ja sõidu eesmärk.");
        if (odometerStart is { } s && odometerEnd is { } e)
        {
            if (e <= s)
                throw new InvalidOperationException("Odomeetri lõpunäit peab olema suurem kui algnäit.");
            if (km <= 0)
                km = e - s;
        }
        if (km is <= 0 or > 2000)
            throw new InvalidOperationException("Kilomeetrid peavad olema 0–2000.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.People.AnyAsync(p => p.OrganizationId == organizationId && p.Id == personId, ct))
            throw new InvalidOperationException("Inimest ei leitud.");
        db.Trips.Add(new Trip
        {
            OrganizationId = organizationId, PersonId = personId, Date = date,
            Route = route.Trim(), Purpose = purpose.Trim(), Kilometres = Math.Round(km, 1),
            OdometerStart = odometerStart, OdometerEnd = odometerEnd,
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteTripAsync(Guid organizationId, Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var trip = await db.Trips.FirstOrDefaultAsync(t => t.OrganizationId == organizationId && t.Id == id, ct);
        if (trip is null)
            return;
        db.Trips.Remove(trip);
        await db.SaveChangesAsync(ct);
    }

    // ── TSD ───────────────────────────────────────────────────────────────────

    public async Task<TsdReport> BuildTsdAsync(Guid organizationId, Period period, CancellationToken ct = default)
    {
        var people = await PeopleAsync(organizationId, includeInactive: true, ct);
        var payroll = await PayrollAsync(organizationId, period, ct);
        var rows = await bank.ListAsync(organizationId, period, ct);

        // Km-hüvitis võib olla eelmise kuu sõitude eest – võta sõidud vajalikest kuudest.
        var months = rows.Where(r => r.Kind == BankKind.Mileage)
            .Select(r => Period.Parse(r.ForPeriod ?? period.Key)).Append(period).ToList();
        var trips = await TripsAsync(organizationId, months.Min(m => m.From), months.Max(m => m.ToInclusive), ct);

        var balances = new Dictionary<Guid, decimal>();
        foreach (var owner in people.Where(p => p.IsOwner))
            balances[owner.Id] = await bank.OwnerBalanceAsync(organizationId, owner.Id, period.ToInclusive, ct);

        var docIds = rows.Where(r => r.DocumentId is not null).Select(r => r.DocumentId!.Value).ToList();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var docs = await db.Documents.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId && docIds.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, ct);

        return TsdReport.Build(period, people, payroll, rows, trips, balances, docs);
    }

    public static string Money(decimal value) => value.ToString("N2", CultureInfo.GetCultureInfo("et-EE"));
}
