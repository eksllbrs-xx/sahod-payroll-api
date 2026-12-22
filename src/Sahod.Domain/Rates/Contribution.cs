namespace Sahod.Domain.Rates;

/// <summary>A monthly contribution: what the employee pays (deducted from pay) and what the employer adds.</summary>
public readonly record struct Contribution(decimal Employee, decimal Employer);

internal static class Check
{
    public static void Rate(decimal rate, string name)
    {
        if (rate is < 0 or > 1)
        {
            throw new PayrollRuleException($"{name} must be between 0 and 1 (a fraction, so 5% is 0.05).");
        }
    }

    public static void Positive(decimal amount, string name)
    {
        if (amount <= 0)
        {
            throw new PayrollRuleException($"{name} must be greater than zero.");
        }
    }
}
