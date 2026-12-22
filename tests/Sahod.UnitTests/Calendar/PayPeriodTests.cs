using Sahod.Domain;
using Sahod.Domain.Calendar;

namespace Sahod.UnitTests.Calendar;

public class PayPeriodTests
{
    [Fact]
    public void First_half_runs_from_the_1st_to_the_15th()
    {
        var period = PayPeriod.StartingOn(new DateOnly(2026, 6, 1));

        Assert.Equal(new DateOnly(2026, 6, 15), period.End);
        Assert.False(period.IsSecondHalf);
        Assert.Equal(15, period.Dates().Count());
    }

    [Theory]
    [InlineData(2028, 2, 29)] // leap year
    [InlineData(2026, 2, 28)]
    [InlineData(2026, 12, 31)]
    [InlineData(2026, 6, 30)]
    public void Second_half_runs_from_the_16th_to_the_end_of_the_month(int year, int month, int lastDay)
    {
        var period = PayPeriod.StartingOn(new DateOnly(year, month, 16));

        Assert.Equal(new DateOnly(year, month, lastDay), period.End);
        Assert.True(period.IsSecondHalf);
        Assert.Equal(new DateOnly(year, month, 1), period.MonthStart);
    }

    [Fact]
    public void A_period_cannot_start_on_another_day() =>
        Assert.Throws<PayrollRuleException>(() => PayPeriod.StartingOn(new DateOnly(2026, 6, 2)));

    [Theory]
    [InlineData(15, 1)]
    [InlineData(16, 16)]
    [InlineData(30, 16)]
    public void Containing_finds_the_period_of_a_date(int day, int expectedStartDay) =>
        Assert.Equal(expectedStartDay, PayPeriod.Containing(new DateOnly(2026, 6, day)).Start.Day);
}
