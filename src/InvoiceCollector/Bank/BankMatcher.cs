using System.Globalization;
using System.Text;

namespace InvoiceCollector.Bank;

/// <summary>Mis pangarida on. Kood pakub, inimene kinnitab.</summary>
public enum BankKind
{
    /// <summary>Pole veel selge – inimene peab ütlema.</summary>
    Unexplained,
    /// <summary>Ostuarve tasumine.</summary>
    PurchaseInvoice,
    /// <summary>Müügiarve laekumine.</summary>
    SalesInvoice,
    /// <summary>Makse Maksu- ja Tolliametile (või tagastus).</summary>
    TaxPayment,
    /// <summary>Panga teenustasu – dokument on väljavõte ise.</summary>
    BankFee,
    /// <summary>Ülekanne oma kontode vahel.</summary>
    OwnTransfer,
    /// <summary>Netopalk töötajale.</summary>
    Salary,
    /// <summary>Dividend osanikule (TSD lisa 7).</summary>
    Dividend,
    /// <summary>Kuluhüvitis: inimene maksis firma kulu isiklikult, firma hüvitab (arve firma nimel).</summary>
    ExpenseReimbursement,
    /// <summary>Isikliku sõiduauto kasutamise hüvitis sõidupäeviku alusel.</summary>
    Mileage,
    /// <summary>Omaniku arvelduskonto: laen omanikult või omanikule, tagasimakse.</summary>
    OwnerAccount,
    /// <summary>Isiklik ost firma kaardiga; omanik maksab firmale tagasi (läheb omaniku arvelduskontole).</summary>
    PrivateOwed,
    /// <summary>Isiklik ost firma kaardiga, mida tagasi ei maksta: erisoodustus (TSD lisa 4).</summary>
    FringeBenefit,
    /// <summary>Firma kulu, millele arvet ei tule (nt riigilõiv, parkimine automaadist).</summary>
    ExpenseWithoutInvoice,
    /// <summary>Muu tulu (toetus, kindlustushüvitis, vara müük ilma arveta…) – selgitus märkuses kohustuslik.</summary>
    OtherIncome,
    /// <summary>Intressitulu pangalt või laenult.</summary>
    Interest,
    /// <summary>Raha tagasi tarnijalt (tagastatud ost, ülemakse, tellimuse tühistus). KM-iga ostu puhul on vaja kreeditarvet.</summary>
    Refund,
}

/// <summary>Arve, millega pangarida võib siduda (ainult see, mida sidumiseks vaja).</summary>
public sealed record MatchCandidate(
    Guid Id,
    InvoiceDirection Direction,
    string? Counterparty,
    string? InvoiceNumber,
    DateOnly? Date,
    decimal? TotalEur,
    decimal? Total,
    string? Currency);

/// <summary>Inimene (töötaja/omanik), kellele või kellelt raha liigub.</summary>
public sealed record MatchPerson(Guid Id, string Name, string? Iban, bool IsOwner);

/// <param name="Certain">true = piisavalt kindel, et pakkuda ilma küsimata (inimene kinnitab ikka).</param>
public sealed record BankSuggestion(BankKind Kind, Guid? DocumentId, Guid? PersonId, string Reason, bool Certain);

/// <summary>
/// Pangarea sidumine reeglitega, ilma AI-ta. Põhimõte: summa peab klappima sendi pealt;
/// nimi või arve number peab kinnitama; kahtluse korral ei seota, vaid küsitakse.
/// </summary>
public static class BankMatcher
{
    /// <summary>Kui kaugel arve kuupäevast võib makse olla (ettemaks / hiline tasumine).</summary>
    const int DaysBefore = 20, DaysAfter = 90;

    public static BankSuggestion Suggest(
        BankEntry entry,
        IReadOnlyCollection<MatchCandidate> invoices,
        IReadOnlyCollection<MatchPerson> people,
        IReadOnlyCollection<string> ownIbans,
        string companyName)
    {
        if (entry.CounterpartyIban is { } iban && ownIbans.Contains(iban))
            return new(BankKind.OwnTransfer, null, null, "teine pool on sinu enda konto", true);
        if (entry.CounterpartyName is { } n && SameName(n, companyName))
            return new(BankKind.OwnTransfer, null, null, "teine pool on sinu ettevõte", true);

        if (IsTaxAuthority(entry))
            return new(BankKind.TaxPayment, null, null, "Maksu- ja Tolliamet", true);

        // Arved enne inimesi: firma kaardiga makstud arve on ikka arve, ka kui nimi juhtub sarnanema.
        if (MatchInvoice(entry, invoices) is { } invoice)
            return invoice;

        if (FindPerson(entry, people) is { } person)
        {
            if (entry.IsIncoming)
                return new(BankKind.OwnerAccount, null, person.Id, $"raha tuli inimeselt {person.Name}: laen firmale või võla tagasimakse?", false);

            // Kuluhüvitis: inimene maksis firma arve ise ja firma maksab talle sama summa.
            var amount = Math.Abs(entry.Amount);
            var paidByPerson = invoices
                .Where(i => i.Direction == InvoiceDirection.Purchase && AmountMatches(i, amount, entry.Currency))
                .Where(i => i.Date is not { } d || (entry.BookingDate >= d && entry.BookingDate <= d.AddDays(DaysAfter)))
                .ToList();
            if (paidByPerson.Count == 1)
                return new(BankKind.ExpenseReimbursement, paidByPerson[0].Id, person.Id,
                    $"sama summa nagu arve {paidByPerson[0].Counterparty} {paidByPerson[0].InvoiceNumber} – kuluhüvitis inimesele {person.Name}?", false);

            return new(BankKind.Unexplained, null, person.Id, $"makse inimesele {person.Name}: palk, dividend, kuluhüvitis, km-hüvitis või laen?", false);
        }

        if (IsBankFee(entry))
            return new(BankKind.BankFee, null, null, "panga teenustasu", true);

        if (entry.IsIncoming && entry.Description is { } text && InterestWords.Any(w => Fold(text).Contains(w, StringComparison.Ordinal)))
            return new(BankKind.Interest, null, null, "intress", entry.CounterpartyIban is null);

        return new(BankKind.Unexplained, null, null,
            entry.IsIncoming ? "laekumine, millele müügiarvet ei leitud" : "arvet ei leitud – otsi postist või märgi, mis see oli", false);
    }

    static BankSuggestion? MatchInvoice(BankEntry entry, IReadOnlyCollection<MatchCandidate> invoices)
    {
        var direction = entry.IsIncoming ? InvoiceDirection.Sale : InvoiceDirection.Purchase;
        var amount = Math.Abs(entry.Amount);
        var text = Fold(entry.SearchText);

        var scored = invoices
            .Where(i => i.Direction == direction)
            .Where(i => AmountMatches(i, amount, entry.Currency))
            .Where(i => i.Date is not { } d || (entry.BookingDate >= d.AddDays(-DaysBefore) && entry.BookingDate <= d.AddDays(DaysAfter)))
            .Select(i =>
            {
                var number = NumberMentioned(i.InvoiceNumber, text);
                var name = NameScore(i.Counterparty, entry.CounterpartyName is { } cp ? Fold(cp) + " " + text : text);
                return (Invoice: i, Number: number, Name: name, Score: (number ? 2 : 0) + name);
            })
            .Where(x => x.Number || x.Name > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Invoice.Date is { } d ? Math.Abs(entry.BookingDate.DayNumber - d.DayNumber) : 999)
            .ToList();

        if (scored.Count == 0)
            return null;

        var best = scored[0];
        // Kaks võrdselt head kandidaati (nt sama tarnija kaks ühesuurust arvet ilma numbrita) – ei arva.
        var tie = scored.Count > 1 && scored[1].Score == best.Score && !best.Number;
        var why = best.Number
            ? $"summa ja arve nr {best.Invoice.InvoiceNumber} klapivad"
            : $"summa ja nimi ({best.Invoice.Counterparty}) klapivad";
        return new(direction == InvoiceDirection.Sale ? BankKind.SalesInvoice : BankKind.PurchaseInvoice,
            best.Invoice.Id, null, tie ? why + ", aga sobivaid arveid on mitu – vali õige" : why, Certain: !tie);
    }

    static bool AmountMatches(MatchCandidate i, decimal amount, string currency) =>
        (currency == "EUR" && i.TotalEur is { } eur && Math.Abs(eur - amount) <= 0.01m)
        || (i.Currency == currency && i.Total is { } t && Math.Abs(t - amount) <= 0.01m);

    static bool NumberMentioned(string? number, string foldedText)
    {
        if (string.IsNullOrWhiteSpace(number))
            return false;
        var n = Fold(number).Replace(" ", "");
        // Liiga lühike number („1“, „12“) leiab end igalt poolt – ei usalda.
        return n.Count(char.IsDigit) >= 3 && foldedText.Replace(" ", "").Contains(n, StringComparison.Ordinal);
    }

    /// <summary>0 = nimi ei klapi; 1 = mõni oluline sõna klapib; 2 = kõik olulised sõnad klapivad.</summary>
    static int NameScore(string? name, string foldedText)
    {
        var words = Words(name);
        if (words.Count == 0)
            return 0;
        var hits = words.Count(w => foldedText.Contains(w, StringComparison.Ordinal));
        return hits == words.Count ? 2 : hits > 0 ? 1 : 0;
    }

    static MatchPerson? FindPerson(BankEntry entry, IReadOnlyCollection<MatchPerson> people) =>
        people.FirstOrDefault(p => p.Iban is { } i && entry.CounterpartyIban == Camt053Reader.Normalize(i))
        ?? people.FirstOrDefault(p => entry.CounterpartyName is { } n && SameName(n, p.Name));

    public static bool IsTaxAuthority(BankEntry entry) =>
        entry.CounterpartyName is { } n && Fold(n).Contains("maksu- ja tolliamet", StringComparison.Ordinal);

    static readonly string[] FeeWords = ["teenustasu", "hooldustasu", "kuutasu", "komisjonitasu", "service fee", "monthly fee", "commission"];

    static readonly string[] InterestWords = ["intress", "interest"];

    static bool IsBankFee(BankEntry entry) =>
        !entry.IsIncoming && entry.CounterpartyIban is null
        && ((entry.BankCode?.Contains("CHRG", StringComparison.Ordinal) ?? false)
            || (entry.Description is { } d && FeeWords.Any(w => Fold(d).Contains(w, StringComparison.Ordinal))));

    /// <summary>Nimed võrdsed, kui olulised sõnad on samad (järjekord, suurtähed, „OÜ“, täpitähed ei loe).</summary>
    public static bool SameName(string a, string b)
    {
        var x = Words(a);
        var y = Words(b);
        return x.Count > 0 && x.ToHashSet().SetEquals(y);
    }

    static readonly HashSet<string> Noise = ["ou", "as", "mtu", "fie", "sa", "uab", "sia", "oy", "ab", "ltd", "llc", "inc", "gmbh", "bv", "limited", "eesti", "estonia", "grupp", "group", "the"];

    static List<string> Words(string? s) =>
        s is null ? [] : Fold(s).Split([' ', ',', '.', '-', '/', '"', '\'', '(', ')', '&'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 3 && !Noise.Contains(w))
            .Distinct()
            .ToList();

    /// <summary>Väiketähed, täpitähed lahti (ä → a), et „Tööriistad“ ja „TOORIISTAD“ klapiks.</summary>
    public static string Fold(string s)
    {
        var normalized = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
