using InvoiceApp.Data;

namespace InvoiceApp.Services;

public enum CheckState { Done, Todo, Problem, NotNeeded }

public sealed record CheckItem(CheckState State, string Title, string Detail, string? Link = null);

/// <summary>
/// Kuu eeltöö kontroll: kas kõik arved ja pangaread on selgitatud, kinnitatud ja e-arveldajas.
/// Deklaratsioone (KMD, TSD) programm ei koosta – KMD teeb e-arveldaja, palgamaksud tulevad pangast
/// (LHV palgamakse) või e-MTA-st. Siin on ainult hoiatused, mis mõjutavad nende andmete õigsust.
/// </summary>
public sealed record MonthClose(Period Period, IReadOnlyList<CheckItem> Items)
{
    public bool Ready => Items.All(i => i.State is CheckState.Done or CheckState.NotNeeded);

    public static MonthClose Build(Organization org, MonthReport report, IReadOnlyList<Document> documents,
        IReadOnlyList<BankTransaction> bank, IReadOnlyList<Person> people,
        IReadOnlyDictionary<Guid, decimal>? ownerBalances = null, IReadOnlyList<Prepayment>? prepayments = null)
    {
        ownerBalances ??= new Dictionary<Guid, decimal>();
        prepayments ??= [];
        var p = report.Period;
        var items = new List<CheckItem>();
        var byId = documents.ToDictionary(d => d.Id);
        var confirmed = documents.Where(d => d.Status == DocumentStatus.Confirmed).ToList();
        var done = bank.Where(t => t.Confirmed).ToList();

        // 1. Pangaväljavõte
        items.Add(bank.Count == 0
            ? new(CheckState.Todo, "Pangaväljavõte", "Selle kuu väljavõtet pole veel laaditud. LHV: Konto väljavõte → periood → vorming XML.", $"pank/{p.Key}")
            : new(CheckState.Done, "Pangaväljavõte", $"{bank.Count} rida, viimane {bank.Max(b => b.BookingDate):dd.MM}.", $"pank/{p.Key}"));

        // 2. Iga pangarida selgitatud ja kinnitatud; puuduvad arved
        if (bank.Count > 0)
        {
            var open = bank.Count(t => !t.Confirmed);
            var unexplained = bank.Count(t => t.Kind == BankKind.Unexplained);
            var missing = bank.Count(t => t.Flag?.Contains("arve puudu", StringComparison.Ordinal) == true);
            items.Add(open == 0
                ? new(CheckState.Done, "Pangaread selgitatud", "Iga makse on seotud arve, maksu või inimesega.", $"pank/{p.Key}")
                : new(unexplained > 0 ? CheckState.Problem : CheckState.Todo, "Pangaread selgitatud",
                    (unexplained > 0 ? $"{unexplained} rida on selgitamata, kokku {open} kinnitamata." : $"{open} pakkumist ootab kinnitust (üks klõps: „Kinnita kindlad“).")
                    + (missing > 0 ? $" {missing} makse puhul on arve puudu – otsi postist või lisa PDF." : ""),
                    $"pank/{p.Key}"));
        }

        // 3. Arved üle vaadatud
        items.Add(report.UnconfirmedCount == 0 && report.Duplicates.Count == 0
            ? new(CheckState.Done, "Arved kinnitatud", $"{confirmed.Count} arvet on kinnitatud.", $"kuu/{p.Key}")
            : new(CheckState.Problem, "Arved kinnitatud",
                string.Join(" ", new[]
                {
                    report.UnconfirmedCount > 0 ? $"{report.UnconfirmedCount} arvet ootab ülevaatust." : null,
                    report.Duplicates.Count > 0 ? $"{report.Duplicates.Count} arvet on topelt." : null,
                }.Where(s => s is not null)), $"kuu/{p.Key}"));

        // 4. Käibemaksu andmed: KMD teeb e-arveldaja, siin ainult see, mis teeks selle valeks
        var kmdDue = NextWorkday(new DateOnly(p.From.Year, p.From.Month, 20).AddMonths(1));
        var vatProblems = new List<string>();
        if (string.IsNullOrEmpty(org.VatNumber))
        {
            // Mitte-KMKR ettevõte, kes ostab välismaalt teenuseid ilma KM-ita: KMS § 21 järgi võib tekkida
            // piiratud maksukohustuslasena registreerimise ja pöördmaksustamise kohustus.
            var foreign = confirmed.Where(d => d.Direction == InvoiceDirection.Purchase
                                               && d.Vat().Treatment is VatTreatment.EuReverseCharge or VatTreatment.NonEuReverseCharge).ToList();
            if (foreign.Count > 0)
                vatProblems.Add($"Ettevõttel pole KMKR numbrit, aga sel kuul on {foreign.Count} välismaist ostu ilma KM-ita (nt {foreign[0].Counterparty()}). Teatud teenuste (nt reklaam, tarkvara litsents) saamisel tekib piiratud maksukohustuslasena registreerimise kohustus (KMS § 21) ja KM tuleb pöördmaksustada.");
        }
        if (report.NonEurCount > 0)
            vatProblems.Add($"{report.NonEurCount} arvel puudub valuutakurss.");
        if (report.AttentionCount > 0)
            vatProblems.Add($"{report.AttentionCount} arvet vajab käibemaksu osas tähelepanu.");
        if (prepayments.FirstOrDefault() is { } first)
            vatProblems.Add($"{prepayments.Count} arve makse tehti sel kuul, aga arve on hilisema kuu KMD-s (nt {first.Document.Counterparty()}, makstud {first.PaidOn:dd.MM}). Ettemaksu korral tekib käive makse kuul (KMS § 11 lg 1) – ava arve ja vali selle kuu KMD.");
        foreach (var t in done.Where(t => t.Kind == BankKind.FringeBenefit && t.DocumentId is { } d && byId.TryGetValue(d, out var doc)
                                          && doc.Status == DocumentStatus.Confirmed && doc.Direction == InvoiceDirection.Purchase && (doc.Data.VatAmount ?? 0) != 0))
            vatProblems.Add($"Isiklik ost {t.CounterpartyName}: arve on kinnitatud ja selle käibemaks läheks sisendkäibemaksuks. Isikliku ostu käibemaksu maha arvata ei saa – ava arve ja märgi „Pole meie arve“.");
        items.Add(vatProblems.Count > 0
            ? new(CheckState.Problem, "Käibemaksu andmed", string.Join(" ", vatProblems), $"kuu/{p.Key}")
            : new(CheckState.NotNeeded, "Käibemaksu andmed",
                string.IsNullOrEmpty(org.VatNumber)
                    ? "Ettevõttel pole KMKR numbrit – KMD-d ei esitata."
                    : $"Korras. KMD koostad ja esitad e-arveldajas, tähtaeg {kmdDue:dd.MM.yyyy}."));

        // 5. Inimestele tehtud maksed: hoiatused, mis TSD-d või seadust puudutavad
        var personNotes = new List<string>();
        var bad = false;
        var salaryPaid = done.Where(t => t.Kind == BankKind.Salary && t.PersonId is not null).Select(t => t.PersonId!.Value).ToHashSet();
        foreach (var person in people.Where(x => x is { Active: true, Contract: ContractType.Employment, SocialTaxMinimum: true } && !salaryPaid.Contains(x.Id)))
        {
            bad = true;
            personNotes.Add($"{person.Name}: töölepinguga töötajale pole sel kuul palka makstud, aga sotsiaalmaks kuumääralt tuleb siiski deklareerida ja tasuda (TSD, e-MTA). Kui kehtib erand, märgi see lehel Inimesed.");
        }
        foreach (var t in done.Where(t => t.Kind == BankKind.ExpenseReimbursement && t.DocumentId is null))
        {
            bad = true;
            personNotes.Add($"Kuluhüvitis {PeopleService.Money(-t.Amount)} €: seotud arve puudub. Maksuvabalt saab hüvitada ainult firma kulu, millel on kuludokument – muidu on see erisoodustus.");
        }
        foreach (var (personId, balance) in ownerBalances.Where(b => b.Value < 0))
        {
            bad = true;
            personNotes.Add($"{people.FirstOrDefault(x => x.Id == personId)?.Name ?? "Omanik"} võlgneb firmale {PeopleService.Money(-balance)} € (laen omanikule või tagasi maksmata isiklikud ostud). Äriseadustiku § 159 järgi ei tohi osaühing anda laenu osanikule, kellel on üle 5% osakapitalist.");
        }
        if (done.Any(t => t.Kind == BankKind.Dividend))
            personNotes.Add("Dividend: vaja on osanike otsust; ettevõtte tulumaks (22/78) deklareeritakse TSD lisal 7.");
        if (done.Any(t => t.Kind == BankKind.FringeBenefit))
            personNotes.Add("Erisoodustus (isiklik ost firma rahaga): deklareeri TSD lisal 4.");
        if (done.Any(t => t.Kind == BankKind.Mileage))
            personNotes.Add("Km-hüvitis: hoia sõidupäevikut; ilma selleta või üle 550 € kuus on see erisoodustus (TSD lisa 4).");
        if (done.Any(t => t.Kind == BankKind.Salary))
            personNotes.Add("Palk: kui maksid selle LHV-s makseliigiga „Palgamakse“, tekkis TSD e-MTA-s ise – kinnita see seal hiljemalt järgmise kuu 10. kuupäevaks.");
        if (personNotes.Count > 0)
            items.Add(new(bad ? CheckState.Problem : CheckState.NotNeeded, "Inimestele tehtud maksed", string.Join(" ", personNotes), bad ? $"pank/{p.Key}" : null));

        // 6. e-arveldaja: kõik kinnitatud on raamatupidamises
        if (org.EArveldajaConnectedAs is null)
        {
            items.Add(new(CheckState.Todo, "e-arveldaja", "Ühenda e-arveldaja (Seaded), siis saab arved ja pangaread sinna saata.", "seaded"));
        }
        else
        {
            var unsentDocs = confirmed.Count(d => d.Direction == InvoiceDirection.Purchase && (d.EArveldajaId is null || d.EArveldajaError is not null));
            var unsentBank = bank.Count(t => t.Confirmed && (t.EArveldajaId is null || t.EArveldajaError is not null));
            items.Add(unsentDocs + unsentBank == 0
                ? new(CheckState.Done, "e-arveldaja", "Kinnitatud ostuarved ja pangaread on e-arveldajas.", $"earveldaja/{p.Key}")
                : new(CheckState.Todo, "e-arveldaja", $"Saatmata: {unsentDocs} ostuarvet, {unsentBank} pangarida.", $"earveldaja/{p.Key}"));
        }

        return new MonthClose(p, items);
    }

    /// <summary>Tähtaeg nädalavahetusel → järgmine esmaspäev. (Riigipühi ei arvesta.)</summary>
    public static DateOnly NextWorkday(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Saturday => date.AddDays(2),
        DayOfWeek.Sunday => date.AddDays(1),
        _ => date,
    };
}
