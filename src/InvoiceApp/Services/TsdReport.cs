using InvoiceApp.Data;

namespace InvoiceApp.Services;

public enum Severity { Info, Warn, Bad }

public sealed record Finding(Severity Severity, string Text, string? Link = null);

public sealed record PayrollLine(Person Person, PayrollEntry Entry, PayrollResult Result);

public sealed record DividendLine(Person? Person, DateOnly Date, decimal Net, decimal CorporateTax);

public sealed record BenefitLine(Person? Person, string What, BenefitTax Tax, string? Code);

public sealed record MileageLine(Person Person, string ForPeriod, int Trips, MileageResult Result);

/// <summary>Töölepinguga töötaja, kellele sel kuul palka ei makstud: sotsiaalmaks kuumääralt (SMS § 2 lg 2).</summary>
public sealed record MinimumSocialTaxLine(Person Person, decimal Base, decimal SocialTax);

/// <summary>
/// Kuu TSD: mida e-MTA-sse sisestada ja kui palju maksukontole kanda. TSD on kassapõhine –
/// arvesse läheb see, mis sel kuul välja maksti (pangaväljavõte), mitte see, mis kuu eest.
/// Programm arvutab ja kontrollib; deklaratsiooni kinnitab e-MTA-s inimene.
/// </summary>
public sealed record TsdReport(
    Period Period,
    TaxYear Year,
    IReadOnlyList<PayrollLine> Payroll,
    IReadOnlyList<DividendLine> Dividends,
    IReadOnlyList<BenefitLine> Benefits,
    IReadOnlyList<MileageLine> Mileage,
    IReadOnlyList<MinimumSocialTaxLine> MinimumSocialTax,
    IReadOnlyList<Finding> Findings)
{
    public decimal IncomeTaxWithheld => Payroll.Sum(p => p.Result.IncomeTax);
    public decimal Pension => Payroll.Sum(p => p.Result.Pension);
    public decimal UnemploymentEmployee => Payroll.Sum(p => p.Result.UnemploymentEmployee);
    public decimal UnemploymentEmployer => Payroll.Sum(p => p.Result.UnemploymentEmployer);
    public decimal SocialTax => Payroll.Sum(p => p.Result.SocialTax) + Benefits.Sum(b => b.Tax.SocialTax) + MinimumSocialTax.Sum(m => m.SocialTax);
    /// <summary>Ettevõtte tulumaks: dividendid (lisa 7) ja erisoodustused (lisa 4).</summary>
    public decimal CorporateIncomeTax => Dividends.Sum(d => d.CorporateTax) + Benefits.Sum(b => b.Tax.IncomeTax);

    public decimal Total => IncomeTaxWithheld + Pension + UnemploymentEmployee + UnemploymentEmployer + SocialTax + CorporateIncomeTax;

    /// <summary>TSD-d pole vaja: väljamakseid, erisoodustusi ega sotsiaalmaksu miinimumkohustust pole.</summary>
    public bool IsEmpty => Payroll.Count == 0 && Dividends.Count == 0 && Benefits.Count == 0 && Mileage.Count == 0 && MinimumSocialTax.Count == 0;

    /// <summary>TSD tähtaeg: järgmise kuu 10. (nädalavahetusel järgmine tööpäev).</summary>
    public DateOnly DueDate => Deadlines.NextWorkday(new DateOnly(Period.From.Year, Period.From.Month, 10).AddMonths(1));

    public static TsdReport Build(
        Period period,
        IReadOnlyList<Person> people,
        IReadOnlyList<PayrollEntry> payroll,
        IReadOnlyList<BankTransaction> bank,
        IReadOnlyList<Trip> trips,
        IReadOnlyDictionary<Guid, decimal> ownerBalances,
        IReadOnlyDictionary<Guid, Document> documents)
    {
        var year = TaxYear.For(period.From.Year);
        var findings = new List<Finding>();
        var byId = people.ToDictionary(p => p.Id);
        var done = bank.Where(t => t.Confirmed).ToList();   // arvutusse lähevad ainult inimese kinnitatud read
        Person? PersonOf(Guid? id) => id is { } i && byId.TryGetValue(i, out var p) ? p : null;

        // ── Palk ───────────────────────────────────────────────────────────────
        var lines = payroll
            .Where(e => byId.ContainsKey(e.PersonId))
            .Select(e => new PayrollLine(byId[e.PersonId], e, EstonianPayroll.Calculate(Input(byId[e.PersonId], e.Gross), year)))
            .ToList();

        var salaryPaid = done.Where(t => t.Kind == BankKind.Salary && t.PersonId is not null)
            .GroupBy(t => t.PersonId!.Value)
            .ToDictionary(g => g.Key, g => -g.Sum(t => t.Amount));

        foreach (var (personId, paid) in salaryPaid)
        {
            var person = PersonOf(personId);
            var expected = lines.Where(l => l.Person.Id == personId).Sum(l => l.Result.Net);
            if (person is null)
                continue;
            if (expected == 0)
            {
                var gross = EstonianPayroll.GrossFromNet(paid, Input(person, 0), year);
                findings.Add(new(Severity.Bad,
                    $"{person.Name}: pangas on netopalk {Money(paid)} €, aga brutopalka pole sisestatud." +
                    (gross is { } g ? $" Sellest netost tuleb bruto {Money(g)} € – lisa see palgareale." : "")));
            }
            else if (Math.Abs(expected - paid) > 0.01m)
            {
                findings.Add(new(Severity.Bad,
                    $"{person.Name}: arvutatud netopalk {Money(expected)} €, pangas makstud {Money(paid)} € (vahe {Money(paid - expected)} €). Kontrolli brutot, II sammast ja maksuvaba tulu."));
            }
        }
        foreach (var line in lines.Where(l => !salaryPaid.ContainsKey(l.Person.Id)))
        {
            findings.Add(new(Severity.Warn,
                $"{line.Person.Name}: palk on sisestatud, aga pangas pole sel kuul palgamakset ({Money(line.Result.Net)} €). TSD on kassapõhine – deklareeri palk kuus, millal see välja maksti."));
        }
        // Väljamakseta kuul tuleb töölepinguga töötaja eest siiski deklareerida ja tasuda sotsiaalmaks kuumääralt
        // (MTA, „Näide 4. Palgata puhkus“), välja arvatud SMS § 2 lg 4 erandid – need märgitakse inimese juures.
        var minimum = people.Where(p => p is { Active: true, Contract: ContractType.Employment, SocialTaxMinimum: true }
                                        && !lines.Any(l => l.Person.Id == p.Id))
            .Select(p => new MinimumSocialTaxLine(p, year.SocialTaxMonthlyBase, TaxYear.Round(year.SocialTaxMonthlyBase * year.SocialTax)))
            .ToList();
        foreach (var m in minimum)
        {
            findings.Add(new(Severity.Warn,
                $"{m.Person.Name}: töölepinguga töötajale pole sel kuul palka makstud, aga sotsiaalmaks kuumääralt ({Money(m.Base)} € × 33% = {Money(m.SocialTax)} €) tuleb deklareerida ja tasuda. Kui kehtib erand (nt töötaja oli terve kuu palgata puhkusel lapsehoolduseks), märgi see lehel Inimesed."));
        }

        // ── Dividendid (lisa 7) ───────────────────────────────────────────────
        var dividends = done.Where(t => t.Kind == BankKind.Dividend)
            .Select(t => new DividendLine(PersonOf(t.PersonId), t.BookingDate, -t.Amount, year.CorporateTaxOnNet(-t.Amount)))
            .ToList();
        if (dividends.Count > 0)
            findings.Add(new(Severity.Info,
                "Dividend: vaja on osanike otsust ja netovara peab pärast väljamakset jääma osakapitalist suuremaks (äriseadustik § 157). Osanikult tulumaksu kinni ei peeta – ettevõte maksab 22/78."));

        // ── Erisoodustused (lisa 4) ───────────────────────────────────────────
        var benefits = done.Where(t => t.Kind == BankKind.FringeBenefit)
            .Select(t => new BenefitLine(PersonOf(t.PersonId),
                $"isiklik ost {t.BookingDate:dd.MM}: {t.CounterpartyName ?? t.Description ?? "kaardimakse"}",
                EstonianPayroll.Benefit(-t.Amount, year), null))
            .ToList();
        foreach (var t in done.Where(t => t.Kind == BankKind.FringeBenefit && t.DocumentId is { } d
                                          && documents.TryGetValue(d, out var doc) && doc.Status == DocumentStatus.Confirmed
                                          && doc.Direction == InvoiceDirection.Purchase && (doc.Data.VatAmount ?? 0) != 0))
        {
            findings.Add(new(Severity.Bad,
                $"Isiklik ost {t.CounterpartyName}: arve on kinnitatud ja selle käibemaks läheb KMD-s sisendkäibemaksuks. Isikliku ostu käibemaksu maha arvata ei saa – ava arve ja märgi „Pole meie arve“.",
                $"dokument/{t.DocumentId}"));
        }

        // ── Isikliku auto hüvitis ─────────────────────────────────────────────
        var mileage = new List<MileageLine>();
        foreach (var group in done.Where(t => t.Kind == BankKind.Mileage && t.PersonId is not null)
                     .GroupBy(t => (Person: t.PersonId!.Value, For: t.ForPeriod ?? period.Key)))
        {
            var person = PersonOf(group.Key.Person);
            if (person is null)
                continue;
            var forPeriod = Period.Parse(group.Key.For);
            var personTrips = trips.Where(t => t.PersonId == person.Id && forPeriod.Contains(t.Date)).ToList();
            var result = EstonianPayroll.Mileage(personTrips.Sum(t => t.Kilometres), -group.Sum(t => t.Amount), year);
            mileage.Add(new MileageLine(person, group.Key.For, personTrips.Count, result));
            if (personTrips.Count == 0)
                findings.Add(new(Severity.Bad,
                    $"{person.Name}: km-hüvitis {Money(result.Paid)} € ({forPeriod.DisplayName} eest), aga sõidupäevikus pole selle kuu sõite. Ilma sõidupäevikuta loeb programm kogu summa erisoodustuseks – lisa sõidud."));
            if (personTrips.Any(t => string.IsNullOrWhiteSpace(t.Purpose) || string.IsNullOrWhiteSpace(t.Route)))
                findings.Add(new(Severity.Warn, $"{person.Name}: mõnel sõidul puudub marsruut või eesmärk – maksuvaba hüvitise jaoks peab sõidupäevik olema täielik."));
            if (result.Excess > 0)
                benefits.Add(new BenefitLine(person, $"km-hüvitis üle piirmäära ({forPeriod.DisplayName})", EstonianPayroll.Benefit(result.Excess, year), "4030"));
        }

        // ── Kuluhüvitis ilma arveta ───────────────────────────────────────────
        foreach (var t in done.Where(t => t.Kind == BankKind.ExpenseReimbursement && t.DocumentId is null))
        {
            findings.Add(new(Severity.Bad,
                $"Kuluhüvitis {Money(-t.Amount)} € ({PersonOf(t.PersonId)?.Name}): seotud arve puudub. Maksuvabalt saab hüvitada ainult firma kulu, millel on kuludokument – muidu on see erisoodustus."));
        }

        // ── Omaniku arvelduskonto ─────────────────────────────────────────────
        foreach (var (personId, balance) in ownerBalances.Where(b => b.Value < 0))
        {
            findings.Add(new(Severity.Bad,
                $"{PersonOf(personId)?.Name ?? "Omanik"} võlgneb firmale {Money(-balance)} € (laen omanikule või tagasi maksmata isiklikud ostud). Äriseadustiku § 159 järgi ei tohi osaühing anda laenu osanikule, kellel on üle 5% osakapitalist. Maksa summa firmale tagasi või aruta raamatupidajaga (dividend, erisoodustus)."));
        }

        var unconfirmed = bank.Count(t => !t.Confirmed && (t.Kind == BankKind.Unexplained || t.PersonId is not null));
        if (unconfirmed > 0)
            findings.Insert(0, new(Severity.Warn, $"{unconfirmed} pangarida on selgitamata või kinnitamata – TSD võib olla puudulik.", $"pank/{period.Key}"));

        return new TsdReport(period, year, lines, dividends, benefits, mileage, minimum, findings);
    }

    public static PayrollInput Input(Person p, decimal gross) =>
        new(gross, p.Contract, p.PensionRate, p.TaxFreeIncome, p.SocialTaxMinimum);

    static string Money(decimal v) => v.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("et-EE"));
}

public static class Deadlines
{
    /// <summary>Tähtaeg nädalavahetusel → järgmine esmaspäev. (Riigipühi ei arvesta – vaata kalendrit.)</summary>
    public static DateOnly NextWorkday(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Saturday => date.AddDays(2),
        DayOfWeek.Sunday => date.AddDays(1),
        _ => date,
    };
}
