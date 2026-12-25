using Sahod.Domain;
using Sahod.Domain.Rates;

namespace Sahod.UnitTests.Rates;

public class WithholdingTableTests
{
    private static readonly WithholdingTable Table = PublishedRates.SemiMonthly2023;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(10_417, 0)]
    [InlineData(11_973.75, 233.51)]     // 15% of 1,556.75 = 233.5125
    [InlineData(16_667, 937.50)]
    [InlineData(20_000, 1_604.10)]      // 937.50 + 20% of 3,333
    [InlineData(333_333, 91_770.70)]
    [InlineData(400_000, 115_104.15)]   // 91,770.70 + 35% of 66,667
    public void Semi_monthly_tax(decimal taxable, decimal expected) =>
        Assert.Equal(expected, Table.TaxOn(taxable));

    [Fact]
    public void Rejects_a_table_that_does_not_start_at_zero() =>
        Assert.Throws<PayrollRuleException>(() => new WithholdingTable(new DateOnly(2026, 1, 1), [new(100, 0, 0.1m)]));

    [Fact]
    public void Rejects_brackets_out_of_order() =>
        Assert.Throws<PayrollRuleException>(() => new WithholdingTable(new DateOnly(2026, 1, 1),
            [new(0, 0, 0), new(20_000, 0, 0.2m), new(10_000, 0, 0.1m)]));

    [Fact]
    public void Rejects_a_base_tax_that_does_not_continue_the_bracket_before()
    {
        var brackets = Table.Brackets.ToArray();
        brackets[3] = brackets[3] with { BaseTax = 4_270.07m }; // digits swapped

        var error = Assert.Throws<PayrollRuleException>(() => new WithholdingTable(new DateOnly(2026, 1, 1), brackets));
        Assert.Contains("bracket 4", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(250_000, 0)]
    [InlineData(400_000, 22_500)]
    [InlineData(600_000, 62_500)]
    [InlineData(2_000_000, 402_500)]
    [InlineData(9_000_000, 2_552_500)]
    public void The_annual_table_follows_the_train_law(decimal taxable, decimal tax) =>
        Assert.Equal(tax, PublishedRates.Annual2023.TaxOn(taxable));
}
