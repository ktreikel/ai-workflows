using InvoiceApp.Data;

namespace InvoiceApp.Services;

public enum CheckState { Done, Todo, Problem, NotNeeded }

public sealed record CheckItem(CheckState State, string Title, string Detail, string? Link = null);

public sealed record TaxPayment(string What, decimal Amount, DateOnly Due);

/// <summary>
/// Kuu sulgemise kontroll: kõik tüütu töö on tehtud, inimene vaatab üle ainult selle,
/// mida masin kindlalt otsustada ei saa. Iga punkt ütleb, mis on korras ja kuhu minna.
/// </summary>
public sealed record MonthClose(Period Period, IReadOnlyList<CheckItem> Items, IReadOnlyList<TaxPayment> Payments)
{
    public bool Ready => Items.All(i => i.State is CheckState.Done or CheckState.NotNeeded);

    public decimal TotalToPay => Payments.Sum(p => p.Amount);

    public static MonthClose Build(Organization org, MonthReport vat, IReadOnlyList<Document> documents,
        IReadOnlyList<BankTransaction> bank, TsdReport? tsd, string? tsdError, IReadOnlyList<Prepayment>? prepayments = null)
    {
        prepayments ??= [];
        var p = vat.Period;
        var items = new List<CheckItem>();

        // 1. Pangaväljavõte
        items.Add(bank.Count == 0
            ? new(CheckState.Todo, "Pangaväljavõte", "Selle kuu väljavõtet pole veel laaditud. LHV: Konto väljavõte → periood → vorming XML.", $"pank/{p.Key}")
            : new(CheckState.Done, "Pangaväljavõte", $"{bank.Count} rida, viimane {bank.Max(b => b.BookingDate):dd.MM}.", $"pank/{p.Key}"));

        // 2. Iga pangarida selgitatud ja kinnitatud
        if (bank.Count > 0)
        {
            var open = bank.Count(t => !t.Confirmed);
            var unexplained = bank.Count(t => t.Kind == BankKind.Unexplained);
            items.Add(open == 0
                ? new(CheckState.Done, "Pangaread selgitatud", "Iga makse on seotud arve, maksu või inimesega.", $"pank/{p.Key}")
                : new(unexplained > 0 ? CheckState.Problem : CheckState.Todo, "Pangaread selgitatud",
                    unexplained > 0
                        ? $"{unexplained} rida on selgitamata, kokku {open} kinnitamata."
                        : $"{open} pakkumist ootab kinnitust (üks klõps: „Kinnita kindlad“).", $"pank/{p.Key}"));
        }

        // 3. Iga kinnitatud ostuarve on makstud, iga müügiarve laekunud (info, mitte takistus)
        var confirmed = documents.Where(d => d.Status == DocumentStatus.Confirmed).ToList();
        var paidDocs = bank.Where(t => t.DocumentId is not null).Select(t => t.DocumentId!.Value).ToHashSet();
        if (bank.Count > 0)
        {
            var unpaidSales = confirmed.Count(d => d.Direction == InvoiceDirection.Sale && !paidDocs.Contains(d.Id));
            var unpaidBuys = confirmed.Count(d => d.Direction == InvoiceDirection.Purchase && !paidDocs.Contains(d.Id));
            items.Add(new(CheckState.Done, "Laekumised ja tasumised",
                unpaidSales + unpaidBuys == 0
                    ? "Kõik selle kuu arved on pangas näha."
                    : $"Sel kuul pangas nägemata: {unpaidSales} müügiarvet, {unpaidBuys} ostuarvet (võivad olla järgmise kuu makse või kaardimakse teiselt kontolt)."));
        }

        // 4. Arved üle vaadatud
        items.Add(vat.UnconfirmedCount == 0 && vat.Duplicates.Count == 0
            ? new(CheckState.Done, "Arved kinnitatud", $"{confirmed.Count} arvet on kinnitatud.", $"kuu/{p.Key}")
            : new(CheckState.Problem, "Arved kinnitatud",
                string.Join(" ", new[]
                {
                    vat.UnconfirmedCount > 0 ? $"{vat.UnconfirmedCount} arvet ootab ülevaatust." : null,
                    vat.Duplicates.Count > 0 ? $"{vat.Duplicates.Count} arvet on topelt." : null,
                }.Where(s => s is not null)), $"kuu/{p.Key}"));

        // 5. KMD
        var payments = new List<TaxPayment>();
        var kmdDue = Deadlines.NextWorkday(new DateOnly(p.From.Year, p.From.Month, 20).AddMonths(1));
        if (string.IsNullOrEmpty(org.VatNumber))
        {
            // Mitte-KMKR ettevõte, kes ostab välismaalt teenuseid ilma KM-ita: KMS § 21 järgi võib tekkida
            // piiratud maksukohustuslasena registreerimise ja pöördmaksustamise kohustus.
            var foreignServices = confirmed.Where(d => d.Direction == InvoiceDirection.Purchase
                                                       && d.Vat().Treatment is VatTreatment.EuReverseCharge or VatTreatment.NonEuReverseCharge).ToList();
            items.Add(foreignServices.Count == 0
                ? new(CheckState.NotNeeded, "Käibedeklaratsioon (KMD)", "Ettevõttel pole KMKR numbrit – KMD-d ei esitata.")
                : new(CheckState.Problem, "Käibedeklaratsioon (KMD)",
                    $"Ettevõttel pole KMKR numbrit, aga sel kuul on {foreignServices.Count} välismaist ostu ilma KM-ita (nt {foreignServices[0].Counterparty()}). Teatud teenuste (nt reklaam, tarkvara litsents) saamisel tekib piiratud maksukohustuslasena registreerimise kohustus (KMS § 21) ja KM tuleb pöördmaksustada. Kontrolli raamatupidajaga.",
                    $"kuu/{p.Key}"));
        }
        else
        {
            var problems = vat.NonEurCount + vat.AttentionCount + prepayments.Count;
            var first = prepayments.FirstOrDefault();
            items.Add(new(problems > 0 ? CheckState.Problem : CheckState.Todo, "Käibedeklaratsioon (KMD)",
                (vat.Payable >= 0 ? $"Tasuda {Money(vat.Payable)} €" : $"Enammakse {Money(-vat.Payable)} €")
                + $", esitada ja tasuda {kmdDue:dd.MM.yyyy}."
                + (vat.NonEurCount > 0 ? $" {vat.NonEurCount} arvel puudub valuutakurss." : "")
                + (vat.AttentionCount > 0 ? $" {vat.AttentionCount} arvet vajab käibemaksu osas tähelepanu." : "")
                + (first is not null
                    ? $" {prepayments.Count} arve makse tehti sel kuul, aga arve on hilisema kuu KMD-s (nt {first.Document.Counterparty()}, makstud {first.PaidOn:dd.MM}). Ettemaksu korral tekib käive makse kuul (KMS § 11 lg 1) – ava arve ja vali selle kuu KMD."
                    : ""),
                $"kuu/{p.Key}"));
            if (vat.Payable > 0)
                payments.Add(new TaxPayment("Käibemaks (KMD)", vat.Payable, kmdDue));
        }

        // 6. TSD
        if (tsdError is not null)
        {
            items.Add(new(CheckState.Problem, "Tulu- ja sotsiaalmaks (TSD)", tsdError, $"tsd/{p.Key}"));
        }
        else if (tsd is not null)
        {
            var bad = tsd.Findings.Count(f => f.Severity == Severity.Bad);
            items.Add(tsd.IsEmpty && bad == 0
                ? new(CheckState.NotNeeded, "Tulu- ja sotsiaalmaks (TSD)", "Sel kuul pole väljamakseid, erisoodustusi ega töölepinguga töötajat, kelle eest maksta sotsiaalmaksu miinimumi – TSD-d ei pea esitama.", $"tsd/{p.Key}")
                : new(bad > 0 ? CheckState.Problem : CheckState.Todo, "Tulu- ja sotsiaalmaks (TSD)",
                    $"Tasuda {Money(tsd.Total)} €, esitada ja tasuda {tsd.DueDate:dd.MM.yyyy}." + (bad > 0 ? $" {bad} probleemi vajab lahendamist." : ""),
                    $"tsd/{p.Key}"));
            if (tsd.Total > 0)
                payments.Add(new TaxPayment("Tulu- ja sotsiaalmaks (TSD)", tsd.Total, tsd.DueDate));
        }

        // 7. e-arveldaja (kui ühendatud): kõik kinnitatud on raamatupidamises
        if (org.EArveldajaConnectedAs is not null)
        {
            var unsentDocs = confirmed.Count(d => d.Direction == InvoiceDirection.Purchase && (d.EArveldajaId is null || d.EArveldajaError is not null));
            var unsentBank = bank.Count(t => t.Confirmed && (t.EArveldajaId is null || t.EArveldajaError is not null));
            items.Add(unsentDocs + unsentBank == 0
                ? new(CheckState.Done, "e-arveldaja", "Kinnitatud ostuarved ja pangaread on e-arveldajas.", $"earveldaja/{p.Key}")
                : new(CheckState.Todo, "e-arveldaja", $"Saatmata: {unsentDocs} ostuarvet, {unsentBank} pangarida.", $"earveldaja/{p.Key}"));
        }

        return new MonthClose(p, items, payments.OrderBy(x => x.Due).ToList());
    }

    static string Money(decimal v) => PayrollService.Money(v);
}
