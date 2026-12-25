namespace Sahod.Domain.Rates;

/// <summary>
/// The rate tables a payslip is computed with. <see cref="Withholding"/> is the semi-monthly withholding table;
/// <see cref="AnnualIncomeTax"/> is the yearly graduated table used for the year-end adjustment (ADR-012).
/// </summary>
public sealed record StatutoryRates(SssTable Sss, PhilHealthTable PhilHealth, PagIbigTable PagIbig, WithholdingTable Withholding, WithholdingTable AnnualIncomeTax);
