using Sahod.Domain;
using Sahod.Domain.Rates;

namespace Sahod.UnitTests.Rates;

public class SssTableTests
{
    private static readonly SssTable Table = PublishedRates.Sss2025;

    [Theory]
    [InlineData(4_000, 5_000)]        // below the minimum
    [InlineData(5_249.99, 5_000)]
    [InlineData(5_250, 5_500)]        // halfway goes up
    [InlineData(26_100, 26_000)]
    [InlineData(34_749.99, 34_500)]
    [InlineData(34_750, 35_000)]
    [InlineData(100_000, 35_000)]     // capped at the maximum
    public void Maps_salary_to_the_monthly_salary_credit(decimal salary, decimal expectedCredit) =>
        Assert.Equal(expectedCredit, Table.SalaryCredit(salary));

    [Theory]
    [InlineData(26_100, 1_300, 2_600)]  // 5% and 10% of 26,000
    [InlineData(100_000, 1_750, 3_500)] // the maximum
    [InlineData(3_000, 250, 500)]       // the minimum
    public void Contributions_are_percentages_of_the_credit(decimal salary, decimal employee, decimal employer) =>
        Assert.Equal(new Contribution(employee, employer), Table.Monthly(salary));

    [Theory]
    [InlineData(14_749.99, 10)] // credit 14,500
    [InlineData(14_750, 30)]    // credit 15,000
    public void Employees_compensation_premium_steps_up_at_a_credit_of_15000(decimal salary, decimal expected) =>
        Assert.Equal(expected, Table.EcPremium(salary));

    [Fact]
    public void Rejects_a_rate_written_as_a_percentage() =>
        Assert.Throws<PayrollRuleException>(() => new SssTable(new DateOnly(2026, 1, 1), 5, 10, 5_000, 35_000, 500, 10, 30, 15_000));

    [Fact]
    public void Rejects_a_maximum_that_is_not_a_whole_number_of_steps() =>
        Assert.Throws<PayrollRuleException>(() => new SssTable(new DateOnly(2026, 1, 1), 0.05m, 0.10m, 5_000, 35_200, 500, 10, 30, 15_000));
}
