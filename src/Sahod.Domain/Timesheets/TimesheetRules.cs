using Sahod.Domain.Calendar;
using Sahod.Domain.Pay;

namespace Sahod.Domain.Timesheets;

/// <summary>
/// What a timesheet entry may contain. Checked when an entry is saved, and again by the calculator, because a
/// holiday added later can change a date's day type.
/// </summary>
public static class TimesheetRules
{
    public static void Check(WorkDay day, DayType type)
    {
        var date = $"{day.Date:yyyy-MM-dd}";
        if (day.RegularHours is < 0 or > PayCalculator.HoursPerDay)
        {
            throw new PayrollRuleException($"{date}: regular hours are 0 to 8; record hours beyond 8 as overtime.");
        }

        if (day.OvertimeHours < 0 || day.NightHours < 0 || day.RegularHours + day.OvertimeHours > 24)
        {
            throw new PayrollRuleException($"{date}: hours can't be negative or add up to more than 24.");
        }

        if (HasMoreThanTwoDecimals(day.RegularHours) || HasMoreThanTwoDecimals(day.OvertimeHours) || HasMoreThanTwoDecimals(day.NightHours))
        {
            throw new PayrollRuleException($"{date}: hours have at most two decimals (7.5, 0.25).");
        }

        if (day.NightHours > day.RegularHours + day.OvertimeHours)
        {
            throw new PayrollRuleException($"{date}: night hours can't be more than the hours worked.");
        }

        if (day.Absent && (type != DayType.OrdinaryWorkingDay || day.RegularHours + day.OvertimeHours > 0))
        {
            throw new PayrollRuleException($"{date}: an absence is a working day with no hours worked.");
        }
    }

    private static bool HasMoreThanTwoDecimals(decimal value) => value != Math.Round(value, 2);
}
