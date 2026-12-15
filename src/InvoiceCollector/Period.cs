using System.Globalization;

namespace InvoiceCollector;

/// <summary>Arvestusperiood (kalendrikuu). Kõik kuupäevad Eesti aja järgi.</summary>
public sealed record Period(DateOnly From, DateOnly ToInclusive)
{
    static readonly CultureInfo Estonian = CultureInfo.GetCultureInfo("et-EE");

    public static TimeZoneInfo Tallinn { get; } = TimeZoneInfo.FindSystemTimeZoneById("Europe/Tallinn");

    /// <summary>Täna Eesti aja järgi.</summary>
    public static DateOnly Today(TimeProvider? clock = null) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime((clock ?? TimeProvider.System).GetUtcNow(), Tallinn).DateTime);

    public static Period Month(int year, int month)
    {
        var from = new DateOnly(year, month, 1);
        return new Period(from, from.AddMonths(1).AddDays(-1));
    }

    public static Period PreviousMonth(DateOnly today)
    {
        var previous = today.AddMonths(-1);
        return Month(previous.Year, previous.Month);
    }

    /// <summary>„2026-11“ → november 2026.</summary>
    public static Period Parse(string yearMonth) =>
        DateOnly.TryParseExact(yearMonth + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? Month(d.Year, d.Month)
            : throw new FormatException($"Kuu peab olema kujul YYYY-MM, näiteks 2026-11 (oli: {yearMonth}).");

    public bool Contains(DateOnly date) => date >= From && date <= ToInclusive;

    /// <summary>„november 2026“</summary>
    public string DisplayName => From.ToString("MMMM yyyy", Estonian);

    /// <summary>„2026-11“</summary>
    public string Key => From.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static DateOnly ToTallinnDate(DateTimeOffset moment) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, Tallinn).DateTime);
}
