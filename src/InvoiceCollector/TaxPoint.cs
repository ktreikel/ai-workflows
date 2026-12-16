using System.Globalization;

namespace InvoiceCollector;

/// <summary>Mis kuupäeva järgi arve käibedeklaratsiooni läheb ja miks.</summary>
public sealed record TaxPointResult(DateOnly Date, string Reason);

/// <summary>
/// Käibe tekkimise aeg (KMS § 11 lg 1) ja sisendkäibemaksu mahaarvamise aeg (KMS § 31 lg 8–9).
///
/// Käive tekib kauba lähetamise või teenuse osutamise päeval või varem, kui raha laekus enne (ettemaks);
/// arve kuupäev üksi käibe aega ei määra. Perioodi eest esitatud arvel loetakse teenus osutatuks
/// perioodi lõpus. Ostja arvab sisendkäibemaksu maha samal perioodil, kui müüjal tekkis käive; kui
/// arve saabus alles pärast selle perioodi KMD tähtaega, siis arve saamise perioodil (KMS § 31 lg 9).
///
/// Kood teab ainult arvel olevaid kuupäevi ja saabumise päeva. Ettemaksu näeb pangarealt (vt kuu kontroll),
/// kauba ühendusesisese soetamise erireeglit (KMS § 11 lg 2) siin ei rakendata – inimene saab kuu muuta.
/// </summary>
public static class TaxPoint
{
    static readonly CultureInfo Estonian = CultureInfo.GetCultureInfo("et-EE");

    /// <param name="purchase">Ostuarve (sisendkäibemaks) või müügiarve (käive).</param>
    /// <param name="receivedFromMail">Saabumise päev on usaldusväärne (kiri postkastis), mitte üleslaadimise päev.</param>
    public static TaxPointResult For(bool purchase, DateOnly? invoiceDate, DateOnly? supplyDate, DateOnly received, bool receivedFromMail)
    {
        DateOnly date;
        string reason;
        if (supplyDate is { } supply)
        {
            date = supply;
            reason = invoiceDate is { } inv && !SameMonth(inv, supply)
                ? $"käibe kuupäev {supply:dd.MM.yyyy} (arve {inv:dd.MM.yyyy})"
                : $"käibe kuupäev {supply:dd.MM.yyyy}";
        }
        else if (invoiceDate is { } inv)
        {
            date = inv;
            reason = "arve kuupäev (käibe kuupäeva arvel pole)";
        }
        else
        {
            date = received;
            reason = "saabumise päev (arvel pole kuupäeva)";
        }

        if (purchase && receivedFromMail && received > KmdDeadline(date))
        {
            reason = $"arve saabus {received:dd.MM.yyyy}, pärast {Month(date)} KMD tähtaega (KMS § 31 lg 9)";
            date = received;
        }
        return new TaxPointResult(date, reason);
    }

    /// <summary>KMD tähtaeg: järgmise kuu 20. kuupäev.</summary>
    public static DateOnly KmdDeadline(DateOnly date) => new DateOnly(date.Year, date.Month, 1).AddMonths(1).AddDays(19);

    public static bool SameMonth(DateOnly a, DateOnly b) => a.Year == b.Year && a.Month == b.Month;

    static string Month(DateOnly d) => d.ToString("MMMM", Estonian);
}
