namespace Sahod.Domain.Pay;

public enum LineKind
{
    /// <summary>Adds to gross pay (an absence is an earning line with a negative amount).</summary>
    Earning,

    /// <summary>Taken from gross pay: the employee's contributions and withholding tax.</summary>
    Deduction,

    /// <summary>Paid by the employer on top of pay; shown on the payslip and in remittance reports.</summary>
    EmployerContribution,
}

/// <summary>One line of a payslip. <see cref="Quantity"/> and <see cref="Rate"/> explain the amount where it is quantity × rate.</summary>
public sealed record PayslipLine(string Code, string Description, LineKind Kind, decimal Amount, decimal? Quantity = null, decimal? Rate = null);

/// <summary>The result of <see cref="PayCalculator.Compute"/>. Every total is a sum of already-rounded lines (ADR-002).</summary>
public sealed record ComputedPayslip(IReadOnlyList<PayslipLine> Lines, decimal TaxablePay)
{
    public decimal Gross => Sum(LineKind.Earning);

    public decimal Deductions => Sum(LineKind.Deduction);

    public decimal Net => Gross - Deductions;

    public decimal EmployerContributions => Sum(LineKind.EmployerContribution);

    public PayslipLine? Line(string code) => Lines.SingleOrDefault(l => l.Code == code);

    private decimal Sum(LineKind kind) => Lines.Where(l => l.Kind == kind).Sum(l => l.Amount);
}
