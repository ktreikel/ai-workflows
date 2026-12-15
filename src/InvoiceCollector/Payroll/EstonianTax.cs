namespace InvoiceCollector.Payroll;

/// <summary>Kuidas inimene firmalt tasu saab. Määrab, millised maksud lisanduvad.</summary>
public enum ContractType
{
    /// <summary>Tööleping: tulumaks, sotsiaalmaks (vähemalt kuumääralt), töötuskindlustus, II sammas.</summary>
    Employment,

    /// <summary>Juhatuse liikme leping: tulumaks, sotsiaalmaks, II sammas; töötuskindlustust ega sotsiaalmaksu miinimumi pole.</summary>
    BoardMember,
}

/// <summary>
/// Ühe aasta maksumäärad. Allikas: Maksu- ja Tolliamet, „Maksumuudatused 2026. aastal“ ja
/// „Maksumuudatused 2027. aastal“. Uue aasta lisamisel lisa rida <see cref="For"/>-i.
/// </summary>
public sealed record TaxYear(
    int Year,
    decimal IncomeTax,             // tulumaks palgalt
    decimal SocialTax,             // sotsiaalmaks
    decimal SocialTaxMonthlyBase,  // sotsiaalmaksu minimaalse kohustuse kuumäär
    decimal UnemploymentEmployee,  // töötuskindlustusmakse töötajalt
    decimal UnemploymentEmployer,  // töötuskindlustusmakse tööandjalt
    decimal TaxFreeMonthly,        // üldine maksuvaba tulu kuus
    decimal CorporateIncomeTax,    // ettevõtte tulumaks (dividend, erisoodustus): 22/78 puhul 0,22
    decimal MileageRate,           // isikliku sõiduauto hüvitis €/km
    decimal MileageMonthlyLimit)   // … ja maksimaalselt kuus
{
    public static TaxYear For(int year) => year switch
    {
        <= 2025 => throw new NotSupportedException($"{year}. aasta maksumäärasid programmis pole (toetatud alates 2026)."),
        2026 => new(2026, 0.22m, 0.33m, 886m, 0.016m, 0.008m, 700m, 0.22m, 0.50m, 550m),
        2027 => new(2027, 0.22m, 0.33m, 946m, 0.016m, 0.008m, 700m, 0.22m, 0.50m, 550m),
        // Uue aasta määrad tulevad riigieelarvega. Kuni neid pole lisatud, ei hakka programm arvama.
        _ => throw new NotSupportedException($"{year}. aasta maksumäärasid pole veel programmi lisatud. Uuenda programmi."),
    };

    /// <summary>Ettevõtte tulumaks netosummalt: 22/78.</summary>
    public decimal CorporateTaxOnNet(decimal net) => Round(net * CorporateIncomeTax / (1 - CorporateIncomeTax));

    internal static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

/// <param name="Gross">Brutotasu, mis kuu jooksul välja maksti (TSD on kassapõhine).</param>
/// <param name="PensionRate">Kohustuslik kogumispension (II sammas): 0, 0,02, 0,04 või 0,06.</param>
/// <param name="TaxFreeIncome">Maksuvaba tulu avalduse järgi (0 kui avaldust pole); kuni aasta kuumäärani.</param>
/// <param name="SocialTaxMinimum">Kas tööandja peab maksma sotsiaalmaksu vähemalt kuumääralt (töölepingu puhul üldjuhul jah).</param>
public sealed record PayrollInput(
    decimal Gross,
    ContractType Contract,
    decimal PensionRate,
    decimal TaxFreeIncome,
    bool SocialTaxMinimum);

public sealed record PayrollResult(
    decimal Gross,
    decimal Pension,
    decimal UnemploymentEmployee,
    decimal TaxFreeApplied,
    decimal IncomeTax,
    decimal Net,
    decimal SocialTaxBase,
    decimal SocialTax,
    decimal UnemploymentEmployer)
{
    /// <summary>Tööandja kogukulu: bruto + sotsiaalmaks + tööandja töötuskindlustus.</summary>
    public decimal EmployerCost => Gross + SocialTax + UnemploymentEmployer;

    /// <summary>Kõik, mis Maksu- ja Tolliametile kandub (kinnipeetud + tööandja maksud).</summary>
    public decimal TaxesToPay => Pension + UnemploymentEmployee + IncomeTax + SocialTax + UnemploymentEmployer;
}

/// <summary>Erisoodustus (nt isiklik ost firma rahaga, km-hüvitis üle piiri): tulumaks 22/78 ja sotsiaalmaks.</summary>
public sealed record BenefitTax(decimal Value, decimal IncomeTax, decimal SocialTax)
{
    public decimal Total => IncomeTax + SocialTax;
}

/// <summary>Isikliku sõiduauto hüvitis: kui palju oli maksuvaba ja kui palju läheb erisoodustuseks.</summary>
public sealed record MileageResult(decimal Kilometres, decimal Allowed, decimal Paid, decimal TaxFree, decimal Excess);

/// <summary>
/// Eesti palgamaksude arvutus. Reeglid (MTA juhendid):
/// <list type="bullet">
/// <item>II sammas ja töötaja töötuskindlustus arvutatakse brutost.</item>
/// <item>Tulumaks = 22% × (bruto − II sammas − töötuskindlustus − maksuvaba tulu); maksuvaba tulu rakendub ainult väljamakse ulatuses.</item>
/// <item>Sotsiaalmaks = 33% brutost, töölepingu puhul vähemalt kuumäärast.</item>
/// <item>Erisoodustus: tulumaks 22/78 hinnast, sotsiaalmaks (hind + tulumaks) × 33%.</item>
/// </list>
/// Kõik summad ümardatakse sendini. Programm arvutab – deklaratsiooni kinnitab inimene.
/// </summary>
public static class EstonianPayroll
{
    public static PayrollResult Calculate(PayrollInput input, TaxYear year)
    {
        if (input.Gross < 0)
            throw new ArgumentOutOfRangeException(nameof(input), "Brutotasu ei saa olla negatiivne.");
        if (input.PensionRate is not (0m or 0.02m or 0.04m or 0.06m))
            throw new ArgumentOutOfRangeException(nameof(input), "II samba määr saab olla 0%, 2%, 4% või 6%.");

        var gross = TaxYear.Round(input.Gross);
        var pension = TaxYear.Round(gross * input.PensionRate);
        var unemploymentEmployee = input.Contract == ContractType.Employment ? TaxYear.Round(gross * year.UnemploymentEmployee) : 0m;

        var beforeTaxFree = gross - pension - unemploymentEmployee;
        var taxFree = Math.Clamp(Math.Min(input.TaxFreeIncome, year.TaxFreeMonthly), 0m, Math.Max(0m, beforeTaxFree));
        var incomeTax = TaxYear.Round(Math.Max(0m, beforeTaxFree - taxFree) * year.IncomeTax);
        var net = gross - pension - unemploymentEmployee - incomeTax;

        var socialBase = input.Contract == ContractType.Employment && input.SocialTaxMinimum
            ? Math.Max(gross, year.SocialTaxMonthlyBase)
            : gross;
        var socialTax = TaxYear.Round(socialBase * year.SocialTax);
        var unemploymentEmployer = input.Contract == ContractType.Employment ? TaxYear.Round(gross * year.UnemploymentEmployer) : 0m;

        return new PayrollResult(gross, pension, unemploymentEmployee, taxFree, incomeTax, net, socialBase, socialTax, unemploymentEmployer);
    }

    /// <summary>
    /// Brutotasu, millest saab etteantud netosumma. Kasulik, kui pangas on näha ainult väljamakstud netopalk:
    /// programm pakub bruto ja inimene kinnitab. null = sellist brutot pole (nt netosumma ebaloogiline).
    /// </summary>
    public static decimal? GrossFromNet(decimal net, PayrollInput template, TaxYear year)
    {
        if (net <= 0)
            return null;
        // Netosumma kasvab brutoga monotoonselt – binaarotsing sentide kaupa.
        long lo = (long)(net * 100), hi = (long)(net * 100 * 2) + 100;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            var result = Calculate(template with { Gross = mid / 100m }, year);
            if (result.Net < net) lo = mid + 1; else hi = mid;
        }
        var gross = lo / 100m;
        return Calculate(template with { Gross = gross }, year).Net == net ? gross : null;
    }

    public static BenefitTax Benefit(decimal value, TaxYear year)
    {
        var v = TaxYear.Round(value);
        var incomeTax = year.CorporateTaxOnNet(v);
        var socialTax = TaxYear.Round((v + incomeTax) * year.SocialTax);
        return new BenefitTax(v, incomeTax, socialTax);
    }

    /// <summary>
    /// Sõidupäeviku järgi: maksuvaba on kuni 0,50 €/km, kuid mitte üle 550 € kalendrikuus.
    /// Mis makstakse üle selle, on erisoodustus (TSD lisa 4).
    /// </summary>
    public static MileageResult Mileage(decimal kilometres, decimal paid, TaxYear year)
    {
        var allowed = Math.Min(TaxYear.Round(kilometres * year.MileageRate), year.MileageMonthlyLimit);
        var taxFree = Math.Min(paid, allowed);
        return new MileageResult(kilometres, allowed, paid, taxFree, paid - taxFree);
    }
}
