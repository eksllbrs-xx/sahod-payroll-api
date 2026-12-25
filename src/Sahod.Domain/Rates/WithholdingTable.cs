namespace Sahod.Domain.Rates;

/// <summary>One row of the BIR table: on taxable pay of at least <see cref="Over"/>, tax is <see cref="BaseTax"/> plus <see cref="Rate"/> of the excess.</summary>
public readonly record struct TaxBracket(decimal Over, decimal BaseTax, decimal Rate);

/// <summary>A BIR tax table on compensation: the semi-monthly withholding table, or the annual graduated table.</summary>
public sealed record WithholdingTable
{
    public WithholdingTable(DateOnly effectiveFrom, IReadOnlyList<TaxBracket> brackets)
    {
        if (brackets.Count == 0 || brackets[0].Over != 0)
        {
            throw new PayrollRuleException("The first tax bracket must start at zero.");
        }

        for (var i = 0; i < brackets.Count; i++)
        {
            var b = brackets[i];
            Check.Rate(b.Rate, $"The rate of tax bracket {i + 1}");
            if (b.BaseTax < 0)
            {
                throw new PayrollRuleException($"The base tax of bracket {i + 1} can't be negative.");
            }

            if (i == 0)
            {
                continue;
            }

            var previous = brackets[i - 1];
            if (b.Over <= previous.Over)
            {
                throw new PayrollRuleException("Tax brackets must be in ascending order with no duplicates.");
            }

            // Each bracket's base tax is the tax at its start under the bracket before. A mismatch is
            // almost always a typo in the table, and would make tax jump at the boundary.
            var expected = previous.BaseTax + (previous.Rate * (b.Over - previous.Over));
            if (Math.Abs(expected - b.BaseTax) > 0.01m)
            {
                throw new PayrollRuleException(
                    $"Tax bracket {i + 1} has base tax {b.BaseTax:0.00}, but the bracket before it reaches {expected:0.00} there.");
            }
        }

        EffectiveFrom = effectiveFrom;
        Brackets = brackets;
    }

    public DateOnly EffectiveFrom { get; }

    public IReadOnlyList<TaxBracket> Brackets { get; }

    public decimal TaxOn(decimal taxablePay)
    {
        if (taxablePay <= 0)
        {
            return 0;
        }

        var bracket = Brackets.Last(b => taxablePay >= b.Over);
        return Money.Round(bracket.BaseTax + (bracket.Rate * (taxablePay - bracket.Over)));
    }
}
