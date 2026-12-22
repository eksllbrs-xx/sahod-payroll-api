using Sahod.Domain.Calendar;

namespace Sahod.Domain.Pay;

/// <summary>
/// Pay multipliers by day type, from the DOLE Handbook on Workers' Statutory Monetary Benefits.
/// Overtime on a premium day is the day's rate plus 30% of it (so 130% × 130% = 169%).
/// </summary>
public static class PremiumRates
{
    /// <summary>Night shift differential: 10% of the hourly rate for that day, for hours between 10 pm and 6 am.</summary>
    public const decimal NightDifferential = 0.10m;

    public static decimal FirstEightHours(DayType type) => type switch
    {
        DayType.OrdinaryWorkingDay => 1.00m,
        DayType.RestDay => 1.30m,
        DayType.SpecialNonWorkingDay => 1.30m,
        DayType.SpecialNonWorkingDayOnRestDay => 1.50m,
        DayType.RegularHoliday => 2.00m,
        DayType.RegularHolidayOnRestDay => 2.60m,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public static decimal Overtime(DayType type) => type switch
    {
        DayType.OrdinaryWorkingDay => 1.25m,
        DayType.RestDay => 1.69m,
        DayType.SpecialNonWorkingDay => 1.69m,
        DayType.SpecialNonWorkingDayOnRestDay => 1.95m,
        DayType.RegularHoliday => 2.60m,
        DayType.RegularHolidayOnRestDay => 3.38m,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Short code used in payslip line codes, e.g. OT_REST.</summary>
    public static string Code(DayType type) => type switch
    {
        DayType.OrdinaryWorkingDay => "ORDINARY",
        DayType.RestDay => "REST",
        DayType.SpecialNonWorkingDay => "SPECIAL",
        DayType.SpecialNonWorkingDayOnRestDay => "SPECIAL_REST",
        DayType.RegularHoliday => "HOLIDAY",
        DayType.RegularHolidayOnRestDay => "HOLIDAY_REST",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public static string Label(DayType type) => type switch
    {
        DayType.OrdinaryWorkingDay => "ordinary working day",
        DayType.RestDay => "rest day",
        DayType.SpecialNonWorkingDay => "special non-working day",
        DayType.SpecialNonWorkingDayOnRestDay => "special non-working day on a rest day",
        DayType.RegularHoliday => "regular holiday",
        DayType.RegularHolidayOnRestDay => "regular holiday on a rest day",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}
