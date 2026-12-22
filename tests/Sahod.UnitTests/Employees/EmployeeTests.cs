using Sahod.Domain;
using Sahod.Domain.Calendar;
using Sahod.Domain.Employees;

namespace Sahod.UnitTests.Employees;

public class EmployeeTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Officer = Guid.NewGuid();

    private static Employee Hired(DateOnly hiredOn) =>
        new(" e-0042 ", "Juan dela Cruz", "Juan@Example.com", hiredOn, WorkCalendar.Weekend, Now);

    [Fact]
    public void Employee_number_and_email_are_normalised()
    {
        var employee = Hired(new DateOnly(2026, 6, 10));

        Assert.Equal("E-0042", employee.EmployeeNo);
        Assert.Equal("juan@example.com", employee.Email);
    }

    [Fact]
    public void Rest_days_round_trip_through_the_stored_bit_set()
    {
        var employee = Hired(new DateOnly(2026, 6, 10));
        employee.Update("Juan dela Cruz", null, new HashSet<DayOfWeek> { DayOfWeek.Sunday, DayOfWeek.Monday }, null);

        Assert.Equal(0b0000011, employee.RestDayMask);
        Assert.Equal(new HashSet<DayOfWeek> { DayOfWeek.Sunday, DayOfWeek.Monday }, employee.RestDays);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Needs_one_or_two_rest_days(int count)
    {
        var days = Enum.GetValues<DayOfWeek>().Take(count).ToHashSet();

        Assert.Throws<PayrollRuleException>(() => Hired(new DateOnly(2026, 6, 10)).Update("Juan", null, days, null));
    }

    [Fact]
    public void Rejects_an_end_date_before_the_hire_date() =>
        Assert.Throws<PayrollRuleException>(() =>
            Hired(new DateOnly(2026, 6, 10)).Update("Juan", null, WorkCalendar.Weekend, new DateOnly(2026, 6, 9)));

    [Fact]
    public void Is_employed_from_the_hire_date_to_the_end_date()
    {
        var employee = Hired(new DateOnly(2026, 6, 10));
        employee.Update("Juan", null, WorkCalendar.Weekend, new DateOnly(2026, 8, 31));

        Assert.False(employee.IsEmployedOn(new DateOnly(2026, 6, 9)));
        Assert.True(employee.IsEmployedOn(new DateOnly(2026, 6, 10)));
        Assert.True(employee.IsEmployedOn(new DateOnly(2026, 8, 31)));
        Assert.False(employee.IsEmployedOn(new DateOnly(2026, 9, 1)));
    }

    [Fact]
    public void The_salary_in_effect_is_the_latest_that_started_on_or_before_the_date()
    {
        var employee = Hired(new DateOnly(2026, 6, 10));
        employee.AddSalary(new DateOnly(2026, 6, 1), 25_000, Officer, Now);
        employee.AddSalary(new DateOnly(2026, 9, 16), 28_000, Officer, Now);

        Assert.Null(employee.SalaryOn(new DateOnly(2026, 5, 31)));
        Assert.Equal(25_000, employee.SalaryOn(new DateOnly(2026, 9, 15))!.MonthlyBasic);
        Assert.Equal(28_000, employee.SalaryOn(new DateOnly(2026, 9, 16))!.MonthlyBasic);
    }

    [Theory]
    [InlineData(2026, 6, 5, 25_000, "the 1st or the 16th")]
    [InlineData(2026, 5, 16, 25_000, "before the pay period the employee was hired in")]
    [InlineData(2026, 7, 1, 0, "above zero")]
    [InlineData(2026, 7, 1, 25_000.505, "at most two decimals")]
    public void Refuses_salaries_that_break_a_rule(int year, int month, int day, decimal amount, string message)
    {
        var employee = Hired(new DateOnly(2026, 6, 10));

        var error = Assert.Throws<PayrollRuleException>(() => employee.AddSalary(new DateOnly(year, month, day), amount, Officer, Now));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Salary_history_cannot_be_overwritten()
    {
        var employee = Hired(new DateOnly(2026, 6, 10));
        employee.AddSalary(new DateOnly(2026, 6, 1), 25_000, Officer, Now);

        var error = Assert.Throws<PayrollRuleException>(() => employee.AddSalary(new DateOnly(2026, 6, 1), 26_000, Officer, Now));
        Assert.Contains("can't be edited", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_employee_has_at_most_one_user_account()
    {
        var employee = Hired(new DateOnly(2026, 6, 10));
        employee.LinkUser(Guid.NewGuid());

        Assert.Throws<PayrollRuleException>(() => employee.LinkUser(Guid.NewGuid()));
    }
}
