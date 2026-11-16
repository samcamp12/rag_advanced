using FinancialRag.Domain.Entities;

namespace FinancialRag.Application.Documents;

public readonly record struct FiscalYearEnd(int Month, int Day);

public sealed record FiscalPeriod(int FiscalYear, int? FiscalQuarter);

public static class FiscalCalendar
{
    public static readonly FiscalYearEnd CalendarYear = new(12, 31);

    public static bool IsAnnual(FilingType type) => type is FilingType.TenK or FilingType.TwentyF;

    /// <summary>
    /// A fiscal year is named after the calendar year in which it ends (a June 2027 year end is FY2027).
    /// 52/53-week calendars end a few days into the next month, so a period ending on day 1-7 counts as the previous month.
    /// </summary>
    public static FiscalPeriod Resolve(DateOnly periodEnd, FilingType type, FiscalYearEnd fiscalYearEnd)
    {
        var reference = ReferenceMonth(periodEnd);
        var year = reference.Month <= fiscalYearEnd.Month ? reference.Year : reference.Year + 1;
        if (IsAnnual(type)) return new FiscalPeriod(year, null);

        var quarter = (reference.Month - fiscalYearEnd.Month - 1 + 24) % 12 / 3 + 1;
        return new FiscalPeriod(year, quarter);
    }

    /// <summary>The fiscal year end implied by an annual report's own period end.</summary>
    public static FiscalYearEnd FromAnnualPeriodEnd(DateOnly periodEnd)
    {
        var reference = ReferenceMonth(periodEnd);
        return new FiscalYearEnd(reference.Month, DateTime.DaysInMonth(reference.Year, reference.Month));
    }

    private static DateOnly ReferenceMonth(DateOnly date) => date.Day <= 7 ? date.AddMonths(-1) : date;
}
