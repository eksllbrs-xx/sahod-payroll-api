namespace Sahod.Domain.Calendar;

/// <summary>Classifies dates for one employee: their weekly rest days plus the company's holiday calendar.</summary>
public sealed class WorkCalendar
{
    private readonly IReadOnlySet<DayOfWeek> _restDays;
    private readonly IReadOnlyDictionary<DateOnly, HolidayKind> _holidays;

    public WorkCalendar(IReadOnlySet<DayOfWeek> restDays, IReadOnlyDictionary<DateOnly, HolidayKind> holidays)
    {
        if (restDays.Count is 0 or > 2)
        {
            // The 12 × 261 daily-rate factor assumes a five-day week (requirements §6).
            throw new PayrollRuleException("An employee has one or two rest days a week.");
        }

        _restDays = restDays;
        _holidays = holidays;
    }

    public IReadOnlySet<DayOfWeek> RestDays => _restDays;

    /// <summary>Saturday and Sunday, the default rest days.</summary>
    public static IReadOnlySet<DayOfWeek> Weekend { get; } = new HashSet<DayOfWeek> { DayOfWeek.Saturday, DayOfWeek.Sunday };

    public DayType Classify(DateOnly date)
    {
        var restDay = _restDays.Contains(date.DayOfWeek);
        return _holidays.TryGetValue(date, out var holiday)
            ? (holiday, restDay) switch
            {
                (HolidayKind.Regular, false) => DayType.RegularHoliday,
                (HolidayKind.Regular, true) => DayType.RegularHolidayOnRestDay,
                (_, false) => DayType.SpecialNonWorkingDay,
                (_, true) => DayType.SpecialNonWorkingDayOnRestDay,
            }
            : restDay ? DayType.RestDay : DayType.OrdinaryWorkingDay;
    }
}
