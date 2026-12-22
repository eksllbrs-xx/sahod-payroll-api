namespace Sahod.Domain;

/// <summary>Rounding for peso amounts (ADR-002).</summary>
public static class Money
{
    /// <summary>Rounds to centavos, half away from zero: the rounding used on every payslip line.</summary>
    public static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Splits a monthly amount over the month's two pay runs. The first run takes the half rounded down
    /// to the centavo, the second takes the rest, so the two always add up to the monthly amount (ADR-006).
    /// </summary>
    public static decimal HalfOfMonthly(decimal monthlyAmount, bool secondHalf)
    {
        var first = Math.Round(monthlyAmount / 2, 2, MidpointRounding.ToZero);
        return secondHalf ? monthlyAmount - first : first;
    }
}
