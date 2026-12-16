using System.Globalization;

namespace InvoiceCollector.Bank;

/// <summary>Varem kinnitatud pangarida – sellest õpitakse, kuidas see ettevõte samu makseid märgib.</summary>
public sealed record HistoryRow(BankEntry Entry, BankKind Kind, Guid? PersonId);

public sealed record HistoryGuess(BankKind Kind, Guid? PersonId, string Reason, string? Flag);

/// <summary>
/// Ajaloost õppimine ja kahtlaste ridade märkimine – ilma AI-ta. Sama saaja või kaardimakse koht,
/// mille inimene on varem kinnitanud, saab sama pakkumise. Kahtlane rida (topelt, tavalisest erinev
/// summa, uus suur saaja) märgitakse ja seda ei kinnitata koos teistega.
/// </summary>
public static class BankHistory
{
    /// <summary>Kes on teine pool: IBAN, nimi või kaardimakse puhul kaupmehe esimene sõna.</summary>
    public static string? Key(BankEntry e)
    {
        if (e.CounterpartyIban is { Length: > 0 } iban)
            return "iban:" + iban;
        if (e.CounterpartyName is { Length: > 0 } name)
            return "nimi:" + string.Join(' ', Words(name));
        var merchant = Words(StripCardNoise(e.Description ?? "")).FirstOrDefault();
        return merchant is null ? null : "kaart:" + merchant;
    }

    /// <summary>Inimloetav nimi AI näidete jaoks.</summary>
    public static string? Display(BankEntry e) =>
        e.CounterpartyName ?? Words(StripCardNoise(e.Description ?? "")).FirstOrDefault();

    public static HistoryGuess? Guess(BankEntry e, Guid? matchedPerson, IReadOnlyList<HistoryRow> history)
    {
        var key = Key(e);
        if (key is null)
            return null;
        var same = history.Where(h => h.Entry.IsIncoming == e.IsIncoming && Key(h.Entry) == key)
            .OrderByDescending(h => h.Entry.BookingDate).ToList();
        if (same.Count == 0)
            return null;

        if (matchedPerson is not null)
        {
            // Inimesele makstakse mitut moodi (palk, dividend, laen) – sama liik ainult sama summa korral.
            var match = same.FirstOrDefault(h => Math.Abs(Math.Abs(h.Entry.Amount) - Math.Abs(e.Amount)) <= Math.Abs(e.Amount) * 0.01m);
            return match is null ? null
                : new HistoryGuess(match.Kind, matchedPerson, $"sama summa nagu {match.Entry.BookingDate:dd.MM.yyyy} ({Name(match.Kind)})", null);
        }

        var last = same[0];
        return last.Kind switch
        {
            BankKind.PurchaseInvoice or BankKind.SalesInvoice =>
                new HistoryGuess(BankKind.Unexplained, null, $"sellelt saajalt on varem olnud arve ({last.Entry.BookingDate:dd.MM.yyyy})", "arve puudu – otsi postist või lisa PDF"),
            BankKind.ExpenseReimbursement or BankKind.Unexplained => null,
            _ => new HistoryGuess(last.Kind, last.PersonId, $"nagu {last.Entry.BookingDate:dd.MM.yyyy} ({Name(last.Kind)})", null),
        };
    }

    /// <summary>Hoiatused, mis nõuavad inimese pilku. Tühi = korras.</summary>
    public static IReadOnlyList<string> Flags(BankEntry e, BankKind kind, IReadOnlyList<HistoryRow> history, IReadOnlyList<BankEntry> sameMonth)
    {
        var flags = new List<string>();
        var key = Key(e);
        var et = CultureInfo.GetCultureInfo("et-EE");

        if (key is not null && sameMonth.Any(o => o.BankRef != e.BankRef && o.Amount == e.Amount && Key(o) == key
                                                  && Math.Abs(o.BookingDate.DayNumber - e.BookingDate.DayNumber) <= 7))
            flags.Add("sama summa samale saajale mitu korda – topeltmakse?");

        // Arvega seotud summa kinnitab arve ise; maksud ja oma kontod kõiguvad loomulikult.
        if (kind is BankKind.PurchaseInvoice or BankKind.SalesInvoice or BankKind.TaxPayment or BankKind.OwnTransfer)
            return flags;

        var amounts = history.Where(h => key is not null && h.Entry.IsIncoming == e.IsIncoming && Key(h.Entry) == key)
            .Select(h => Math.Abs(h.Entry.Amount)).Order().ToList();
        var amount = Math.Abs(e.Amount);
        if (amounts.Count >= 2)
        {
            var median = amounts[amounts.Count / 2];
            if (Math.Abs(amount - median) > Math.Max(10m, median * 0.3m))
                flags.Add($"summa erineb tavalisest (tavaliselt ~{median.ToString("N2", et)} €)");
        }
        else if (amounts.Count == 0 && !e.IsIncoming && amount >= 200m && kind != BankKind.Unexplained)
        {
            flags.Add("uus saaja, suur summa");
        }
        return flags;
    }

    static string StripCardNoise(string s)
    {
        // „(..4411) 2026-11-03 12:34 BOLT.EU/O/2611 Tallinn“ → „BOLT.EU/O/ Tallinn“
        var depth = 0;
        var chars = s.Where(c =>
        {
            if (c == '(') depth++;
            var keep = depth == 0 && !char.IsDigit(c);
            if (c == ')') depth = Math.Max(0, depth - 1);
            return keep;
        });
        return new string(chars.ToArray());
    }

    static IEnumerable<string> Words(string s) =>
        System.Text.RegularExpressions.Regex.Split(BankMatcher.Fold(s), @"[^\p{L}]+")
            .Where(w => w.Length >= 3 && w is not ("ou" or "as" or "makse" or "kaardimakse" or "ost" or "card" or "purchase"));

    static string Name(BankKind k) => k switch
    {
        BankKind.Salary => "palk",
        BankKind.Dividend => "dividend",
        BankKind.Mileage => "km-hüvitis",
        BankKind.OwnerAccount => "omaniku laen",
        BankKind.PrivateOwed => "isiklik, maksan tagasi",
        BankKind.FringeBenefit => "isiklik, erisoodustus",
        BankKind.ExpenseWithoutInvoice => "kulu ilma arveta",
        BankKind.TaxPayment => "maksud",
        BankKind.BankFee => "pangatasu",
        BankKind.OwnTransfer => "oma kontode vahel",
        BankKind.OtherIncome => "muu tulu",
        BankKind.Interest => "intress",
        BankKind.Refund => "tagastus tarnijalt",
        _ => k.ToString(),
    };
}
