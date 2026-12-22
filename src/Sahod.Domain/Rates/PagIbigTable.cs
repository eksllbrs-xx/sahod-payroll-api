namespace Sahod.Domain.Rates;

/// <summary>
/// Pag-IBIG (HDMF) contributions: percentages of the monthly salary, capped at <see cref="MaximumFundSalary"/>.
/// Employees earning <see cref="LowSalaryThreshold"/> or less pay the lower rate.
/// </summary>
public sealed record PagIbigTable
{
    public PagIbigTable(
        DateOnly effectiveFrom,
        decimal employeeRate,
        decimal employeeRateLowSalary,
        decimal lowSalaryThreshold,
        decimal employerRate,
        decimal maximumFundSalary)
    {
        Check.Rate(employeeRate, "The Pag-IBIG employee rate");
        Check.Rate(employeeRateLowSalary, "The Pag-IBIG low-salary employee rate");
        Check.Rate(employerRate, "The Pag-IBIG employer rate");
        Check.Positive(lowSalaryThreshold, "The Pag-IBIG low-salary threshold");
        Check.Positive(maximumFundSalary, "The maximum fund salary");

        EffectiveFrom = effectiveFrom;
        EmployeeRate = employeeRate;
        EmployeeRateLowSalary = employeeRateLowSalary;
        LowSalaryThreshold = lowSalaryThreshold;
        EmployerRate = employerRate;
        MaximumFundSalary = maximumFundSalary;
    }

    public DateOnly EffectiveFrom { get; }
    public decimal EmployeeRate { get; }
    public decimal EmployeeRateLowSalary { get; }
    public decimal LowSalaryThreshold { get; }
    public decimal EmployerRate { get; }
    public decimal MaximumFundSalary { get; }

    public Contribution Monthly(decimal monthlySalary)
    {
        var fundSalary = Math.Min(monthlySalary, MaximumFundSalary);
        var employeeRate = monthlySalary <= LowSalaryThreshold ? EmployeeRateLowSalary : EmployeeRate;
        return new Contribution(Money.Round(fundSalary * employeeRate), Money.Round(fundSalary * EmployerRate));
    }
}
