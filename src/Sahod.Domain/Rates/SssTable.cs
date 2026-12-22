namespace Sahod.Domain.Rates;

/// <summary>
/// SSS contributions. The salary is mapped to a monthly salary credit (MSC): the nearest step of
/// <see cref="CreditStep"/> (a salary exactly halfway goes up), kept between <see cref="MinimumCredit"/>
/// and <see cref="MaximumCredit"/>. Contributions are percentages of the MSC; the employer also pays the
/// Employees' Compensation (EC) premium.
/// </summary>
public sealed record SssTable
{
    public SssTable(
        DateOnly effectiveFrom,
        decimal employeeRate,
        decimal employerRate,
        decimal minimumCredit,
        decimal maximumCredit,
        decimal creditStep,
        decimal ecBelowThreshold,
        decimal ecFromThreshold,
        decimal ecThresholdCredit)
    {
        Check.Rate(employeeRate, "The SSS employee rate");
        Check.Rate(employerRate, "The SSS employer rate");
        Check.Positive(minimumCredit, "The minimum salary credit");
        Check.Positive(creditStep, "The salary credit step");
        if (maximumCredit <= minimumCredit || (maximumCredit - minimumCredit) % creditStep != 0)
        {
            throw new PayrollRuleException("The maximum salary credit must be above the minimum, a whole number of steps away.");
        }

        if (ecBelowThreshold < 0 || ecFromThreshold < 0)
        {
            throw new PayrollRuleException("The EC premium can't be negative.");
        }

        EffectiveFrom = effectiveFrom;
        EmployeeRate = employeeRate;
        EmployerRate = employerRate;
        MinimumCredit = minimumCredit;
        MaximumCredit = maximumCredit;
        CreditStep = creditStep;
        EcBelowThreshold = ecBelowThreshold;
        EcFromThreshold = ecFromThreshold;
        EcThresholdCredit = ecThresholdCredit;
    }

    public DateOnly EffectiveFrom { get; }
    public decimal EmployeeRate { get; }
    public decimal EmployerRate { get; }
    public decimal MinimumCredit { get; }
    public decimal MaximumCredit { get; }
    public decimal CreditStep { get; }
    public decimal EcBelowThreshold { get; }
    public decimal EcFromThreshold { get; }
    public decimal EcThresholdCredit { get; }

    /// <summary>
    /// The monthly salary credit for a monthly salary. With ₱500 steps, ₱5,250 to ₱5,749.99 maps to ₱5,500.
    /// </summary>
    public decimal SalaryCredit(decimal monthlySalary)
    {
        var steps = Math.Floor((monthlySalary + (CreditStep / 2)) / CreditStep);
        return Math.Clamp(steps * CreditStep, MinimumCredit, MaximumCredit);
    }

    /// <summary>The monthly contribution; the employer part excludes the EC premium (see <see cref="EcPremium"/>).</summary>
    public Contribution Monthly(decimal monthlySalary)
    {
        var credit = SalaryCredit(monthlySalary);
        return new Contribution(Money.Round(credit * EmployeeRate), Money.Round(credit * EmployerRate));
    }

    /// <summary>The employer's monthly Employees' Compensation premium.</summary>
    public decimal EcPremium(decimal monthlySalary) =>
        SalaryCredit(monthlySalary) >= EcThresholdCredit ? EcFromThreshold : EcBelowThreshold;
}
