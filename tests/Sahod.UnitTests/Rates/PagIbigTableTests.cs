using Sahod.Domain.Rates;

namespace Sahod.UnitTests.Rates;

public class PagIbigTableTests
{
    [Theory]
    [InlineData(1_500, 15, 30)]        // 1% employee at 1,500 or less; employer always 2%
    [InlineData(1_500.01, 30, 30)]
    [InlineData(8_000, 160, 160)]
    [InlineData(26_100, 200, 200)]     // fund salary capped at 10,000
    public void Contributions_by_salary(decimal salary, decimal employee, decimal employer) =>
        Assert.Equal(new Contribution(employee, employer), PublishedRates.PagIbig2024.Monthly(salary));
}
