namespace Sahod.Domain.Calendar;

/// <summary>A semi-monthly pay period: the 1st to the 15th, or the 16th to the last day of the month.</summary>
public readonly record struct PayPeriod
{
    private PayPeriod(DateOnly start, DateOnly end)
    {
        Start = start;
        End = end;
    }

    public DateOnly Start { get; }

    public DateOnly End { get; }

    /// <summary>True for the 16th-to-end period, the second of the month's two runs.</summary>
    public bool IsSecondHalf => Start.Day == 16;

    /// <summary>The first day of the month the period belongs to.</summary>
    public DateOnly MonthStart => new(Start.Year, Start.Month, 1);

    /// <summary>The period starting on <paramref name="start"/>, which must be the 1st or the 16th.</summary>
    public static PayPeriod StartingOn(DateOnly start) => start.Day switch
    {
        1 => new PayPeriod(start, new DateOnly(start.Year, start.Month, 15)),
        16 => new PayPeriod(start, new DateOnly(start.Year, start.Month, DateTime.DaysInMonth(start.Year, start.Month))),
        _ => throw new PayrollRuleException("A pay period starts on the 1st or the 16th of a month."),
    };

    /// <summary>The period that contains <paramref name="date"/>.</summary>
    public static PayPeriod Containing(DateOnly date) =>
        StartingOn(new DateOnly(date.Year, date.Month, date.Day <= 15 ? 1 : 16));

    public bool Contains(DateOnly date) => date >= Start && date <= End;

    /// <summary>Every date of the period, in order.</summary>
    public IEnumerable<DateOnly> Dates()
    {
        for (var d = Start; d <= End; d = d.AddDays(1))
        {
            yield return d;
        }
    }

    public override string ToString() => $"{Start:yyyy-MM-dd} to {End:yyyy-MM-dd}";
}
