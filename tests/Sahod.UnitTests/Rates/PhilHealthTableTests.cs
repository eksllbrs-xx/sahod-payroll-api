using Sahod.Domain;
using Sahod.Domain.Rates;

namespace Sahod.UnitTests.Rates;

public class PhilHealthTableTests
{
    [Theory]
    [InlineData(8_000, 250, 250)]       // floor: 5% of 10,000 = 500
    [InlineData(26_100, 652.50, 652.50)] // 5% of 26,100 = 1,305
    [InlineData(25_555, 638.87, 638.88)] // 1,277.75: the odd centavo goes to the employer
    [InlineData(150_000, 2_500, 2_500)] // ceiling: 5% of 100,000 = 5,000
    public void Premium_is_shared_equally(decimal salary, decimal employee, decimal employer) =>
        Assert.Equal(new Contribution(employee, employer), PublishedRates.PhilHealth2024.Monthly(salary));

    [Fact]
    public void Rejects_a_ceiling_below_the_floor() =>
        Assert.Throws<PayrollRuleException>(() => new PhilHealthTable(new DateOnly(2026, 1, 1), 0.05m, 10_000, 9_000));
}
