using Sahod.Domain;
using Sahod.Domain.Calendar;
using Sahod.Domain.Pay;
using Sahod.Domain.Timesheets;

namespace Sahod.UnitTests.Timesheets;

public class TimesheetRulesTests
{
    private static readonly DateOnly Day = new(2026, 6, 2);

    [Theory]
    [InlineData(7.5, 0.25, 0)]
    [InlineData(8, 4, 12)]
    [InlineData(0, 0, 0)]
    public void Accepts_hours_with_up_to_two_decimals(decimal regular, decimal overtime, decimal night) =>
        TimesheetRules.Check(new WorkDay(Day, regular, overtime, night), DayType.OrdinaryWorkingDay);

    [Fact]
    public void Rejects_hours_with_more_than_two_decimals()
    {
        var error = Assert.Throws<PayrollRuleException>(() => TimesheetRules.Check(new WorkDay(Day, 7.333m), DayType.OrdinaryWorkingDay));
        Assert.Contains("two decimals", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(DayType.RestDay)]
    [InlineData(DayType.RegularHoliday)]
    [InlineData(DayType.SpecialNonWorkingDay)]
    public void An_absence_is_only_possible_on_an_ordinary_working_day(DayType type) =>
        Assert.Throws<PayrollRuleException>(() => TimesheetRules.Check(new WorkDay(Day, 0, Absent: true), type));
}
