namespace Sahod.Domain.Rates;

/// <summary>
/// PhilHealth premium: <see cref="Rate"/> of the monthly basic salary, with the salary first kept between
/// <see cref="IncomeFloor"/> and <see cref="IncomeCeiling"/>. Employee and employer share it equally.
/// </summary>
public sealed record PhilHealthTable
{
    public PhilHealthTable(DateOnly effectiveFrom, decimal rate, decimal incomeFloor, decimal incomeCeiling)
    {
        Check.Rate(rate, "The PhilHealth rate");
        Check.Positive(incomeFloor, "The PhilHealth income floor");
        if (incomeCeiling <= incomeFloor)
        {
            throw new PayrollRuleException("The PhilHealth income ceiling must be above the floor.");
        }

        EffectiveFrom = effectiveFrom;
        Rate = rate;
        IncomeFloor = incomeFloor;
        IncomeCeiling = incomeCeiling;
    }

    public DateOnly EffectiveFrom { get; }
    public decimal Rate { get; }
    public decimal IncomeFloor { get; }
    public decimal IncomeCeiling { get; }

    /// <summary>The monthly premium. An odd centavo goes to the employer, so the employee never pays more than half.</summary>
    public Contribution Monthly(decimal monthlySalary)
    {
        var premium = Money.Round(Math.Clamp(monthlySalary, IncomeFloor, IncomeCeiling) * Rate);
        var employee = Math.Round(premium / 2, 2, MidpointRounding.ToZero);
        return new Contribution(employee, premium - employee);
    }
}
