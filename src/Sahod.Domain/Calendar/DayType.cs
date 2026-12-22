namespace Sahod.Domain.Calendar;

/// <summary>The kinds of day that the Labor Code pays differently.</summary>
public enum DayType
{
    OrdinaryWorkingDay,
    RestDay,
    SpecialNonWorkingDay,
    SpecialNonWorkingDayOnRestDay,
    RegularHoliday,
    RegularHolidayOnRestDay,
}

public enum HolidayKind
{
    /// <summary>For example New Year's Day or Independence Day: paid even if not worked.</summary>
    Regular,

    /// <summary>For example Ninoy Aquino Day or All Saints' Day.</summary>
    SpecialNonWorking,
}

public static class DayTypeExtensions
{
    /// <summary>True for the day types that fall on the employee's rest day.</summary>
    public static bool IsRestDay(this DayType type) =>
        type is DayType.RestDay or DayType.SpecialNonWorkingDayOnRestDay or DayType.RegularHolidayOnRestDay;
}
