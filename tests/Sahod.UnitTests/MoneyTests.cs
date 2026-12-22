using Sahod.Domain;

namespace Sahod.UnitTests;

public class MoneyTests
{
    [Theory]
    [InlineData(0.125, 0.13)]
    [InlineData(0.124, 0.12)]
    [InlineData(-0.125, -0.13)]
    [InlineData(233.5125, 233.51)]
    public void Round_goes_to_centavos_half_away_from_zero(decimal amount, decimal expected) =>
        Assert.Equal(expected, Money.Round(amount));

    [Theory]
    [InlineData(1300, 650, 650)]
    [InlineData(638.87, 319.43, 319.44)] // the odd centavo goes to the second run
    [InlineData(0.01, 0, 0.01)]
    public void HalfOfMonthly_splits_so_both_halves_add_up(decimal monthly, decimal first, decimal second)
    {
        Assert.Equal(first, Money.HalfOfMonthly(monthly, secondHalf: false));
        Assert.Equal(second, Money.HalfOfMonthly(monthly, secondHalf: true));
        Assert.Equal(monthly, first + second);
    }
}
