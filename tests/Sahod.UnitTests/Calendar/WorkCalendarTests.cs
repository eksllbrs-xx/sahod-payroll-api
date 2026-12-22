using Sahod.Domain;
using Sahod.Domain.Calendar;

namespace Sahod.UnitTests.Calendar;

public class WorkCalendarTests
{
    // June 2026: the 12th (Independence Day) is a Friday, the 13th a Saturday, the 15th a Monday.
    private static readonly WorkCalendar Calendar = new(WorkCalendar.Weekend, new Dictionary<DateOnly, HolidayKind>
    {
        [new DateOnly(2026, 6, 12)] = HolidayKind.Regular,
        [new DateOnly(2026, 6, 13)] = HolidayKind.Regular,
        [new DateOnly(2026, 6, 3)] = HolidayKind.SpecialNonWorking,
        [new DateOnly(2026, 6, 14)] = HolidayKind.SpecialNonWorking,
    });

    [Theory]
    [InlineData(15, DayType.OrdinaryWorkingDay)]
    [InlineData(6, DayType.RestDay)]
    [InlineData(7, DayType.RestDay)]
    [InlineData(3, DayType.SpecialNonWorkingDay)]
    [InlineData(14, DayType.SpecialNonWorkingDayOnRestDay)]
    [InlineData(12, DayType.RegularHoliday)]
    [InlineData(13, DayType.RegularHolidayOnRestDay)]
    public void Classifies_each_kind_of_day(int day, DayType expected) =>
        Assert.Equal(expected, Calendar.Classify(new DateOnly(2026, 6, day)));

    [Fact]
    public void Rest_days_can_be_any_weekday()
    {
        var calendar = new WorkCalendar(new HashSet<DayOfWeek> { DayOfWeek.Sunday, DayOfWeek.Monday }, new Dictionary<DateOnly, HolidayKind>());

        Assert.Equal(DayType.RestDay, calendar.Classify(new DateOnly(2026, 6, 15)));
        Assert.Equal(DayType.OrdinaryWorkingDay, calendar.Classify(new DateOnly(2026, 6, 13)));
    }

    [Fact]
    public void An_employee_has_one_or_two_rest_days() =>
        Assert.Throws<PayrollRuleException>(() => new WorkCalendar(new HashSet<DayOfWeek>(), new Dictionary<DateOnly, HolidayKind>()));
}
